# Cancellation propagation

Scanner rules: `CAN001`-`CAN006`, `ENU004`. `SRC/` = `https://github.com/davidfowl/AspNetCoreDiagnosticScenarios/blob/bcc7ca394eeb7113da6b3071f738ee5361b67db3/`.

## Model
Cancellation is cooperative: a token only works if every layer accepts it and passes it to the next cancellable operation. One dropped token makes the whole chain uncancellable from that point down.

## ASP.NET Core request cancellation
- `HttpContext.RequestAborted` fires when the client disconnects (or the server aborts the request). MVC controller actions and Minimal API handlers can simply declare a `CancellationToken` parameter; it is bound to `RequestAborted` (verify on the target version/binding source). Middleware uses `context.RequestAborted`.
- Without it, abandoned requests keep running: DB queries, outbound HTTP calls, report generation continue after the client left - wasted capacity amplifies load spikes (retry storms).
- **Do not** pass `RequestAborted` to work that must finish despite the client leaving (payment capture, outbox write, audit log, compensating action). Use `CancellationToken.None` or the host's stopping token and *document why*. This is the most common false positive for CAN rules.

## Source scenarios
- *Always flow `CancellationToken`(s) to APIs that take a `CancellationToken`* - `SRC/AsyncGuidance.md#always-flow-cancellationtokens-to-apis-that-take-a-cancellationtoken`. A method takes a token but calls `stream.ReadAsync(buffer, 0, n)` without it: the operation is effectively not cancellable.
- *Always dispose `CancellationTokenSource`(s) used for timeouts* - `SRC/AsyncGuidance.md#always-dispose-cancellationtokensources-used-for-timeouts`. `new CancellationTokenSource(TimeSpan)` / `CancelAfter` start a timer; not disposing leaves it queued until it fires (timer-queue pressure, retained objects).
- *Cancelling uncancellable operations* - `SRC/AsyncGuidance.md#cancelling-uncancellable-operations`. `Task.WhenAny(task, Task.Delay(-1, token))` leaks a registration if the token never fires; hand-rolled `TimeoutAfter` leaks a timer. On .NET 6+ use `task.WaitAsync(timeout, token)`. Caveat: the underlying operation keeps running after `WaitAsync` gives up - you stop *waiting*, you do not stop *work*.
- Scenarios `CancelAsyncOperationController` (`cancellation-1/2/3`: no dispose / dispose / `HttpClient.Timeout` configured once at registration) and `CancelLegacyOperationController` (`WithCancellation`-style wrapping of an API that has no token).

## Defect catalogue

| Defect | Detect | Fix | Typical severity |
|---|---|---|---|
| Public async I/O method has no `CancellationToken` parameter (controller action, repository, service interface) | `CAN002` + signature review | Add `CancellationToken cancellationToken = default` (last parameter); add through the interface and every override/implementation | Medium (Info for internal one-shot code) |
| Token accepted but not forwarded to a call that has a token overload (`ToListAsync()`, `SaveChangesAsync()`, `SendAsync(req)`, `ReadAsync(buf,0,n)`, `Task.Delay(1000)`, `stream.CopyToAsync(dst)`) | `CAN001` (call lacks the token variable) | pass it; analyzer CA2016 finds many | Medium; High if the dropped call is the long pole and sits on the request path |
| Token replaced by `CancellationToken.None`/`default` where one is in scope | `CAN004` | forward the real one, or document why | Medium |
| Token replaced by a new unrelated source and the caller's is never linked | manual | `CancellationTokenSource.CreateLinkedTokenSource(caller, timeoutCts.Token)` | Medium |
| `CancellationTokenSource` not disposed (`new CancellationTokenSource(timeout)` / `CancelAfter` / linked) | `CAN003` | `using var cts = ...`; for `CreateLinkedTokenSource` always dispose | Low-Medium (High if per-request on a hot path) |
| CTS shared and `Cancel()`ed then reused | manual | create per operation (`TryReset` only in advanced cases) | Medium |
| Long-running loop in a token-aware method never checks/awaits with the token | `CAN006` | `while (!ct.IsCancellationRequested)` / `ct.ThrowIfCancellationRequested()` / pass token to every await inside | Medium (High in `BackgroundService` loops that ignore `stoppingToken`: host shutdown hangs until the grace period expires) |
| `catch (Exception)` around awaited work swallows `OperationCanceledException` and treats cancellation as failure (logs error, returns 500, retries) | `CAN005` | `catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw/return }` before the general catch, or `when (ex is not OperationCanceledException)` | Medium |
| Client-aborted request logged as error / returned as 500 | manual | handle OCE where `RequestAborted.IsCancellationRequested`; return without body (ASP.NET Core treats abandoned requests as such; a 499-style code is custom) | Low |
| `RequestAborted` passed to background/fire-and-forget work | manual | do not; use host lifetime token | High (silent data loss) |
| Token passed to the *wrong* operation of a pair, or a token-less `.Wait()`/`.Result` | manual | forward correctly; remove blocking | Medium |
| `Task.Run(() => work, token)`: the token only prevents *starting*; the delegate must observe it too | manual | pass and check the token inside | Low |
| `IAsyncEnumerable` iterator without `[EnumeratorCancellation]` / `await foreach` without `.WithCancellation(ct)` | `ENU001`, `ENU004` | see `async-enumeration.md` | Medium |
| HttpClient default 100 s timeout assumed enough / `Timeout = Infinite` | config review | configure per client at registration, plus per-call token | Low-Medium |

## Following a token through the layers (three-layer example)
Controller (`CancellationToken ct` bound) -> `OrderService.GetAsync(id, ct)` -> `OrderRepository.GetAsync(id)` (no token param!) -> `db.Orders.FirstAsync(...)` (no token). Report **one** finding at the first break (the repository signature + the EF call), list the upstream frames as "affected callers", and fix bottom-up so the build stays green (add optional parameter at the bottom with `= default`, then thread it upward). Check interface + all implementations + decorators + test doubles (`find_implementations`).

## Context-aware fix rules
- Prefer adding `CancellationToken cancellationToken = default` as the final parameter so existing call sites compile; do not break public API contracts without noting it (binary compatibility: adding an optional parameter is source-compatible but binary-breaking for compiled consumers).
- Name it `cancellationToken`; in ASP.NET Core actions `ct` is fine, be consistent with the codebase.
- EF Core: pass the token to every `...Async` query/`SaveChangesAsync`; cancelling mid-`SaveChanges` rolls back the implicit transaction, but cancelling after the commit started on the server may leave the outcome unknown to the caller - consider that for non-idempotent writes.
- `Task.Delay(ms, ct)`, `SemaphoreSlim.WaitAsync(ct)`, `Channel` reads/writes, `Stream.*Async(..., ct)`, `HttpClient.*Async(..., ct)`, `ReadFormAsync(ct)`, Azure SDK `*Async(..., cancellationToken)`, StackExchange.Redis (mostly **no** token support: use `WaitAsync(ct)` on the returned task and state the limitation), Dapper (`CommandDefinition` with `cancellationToken`) all accept tokens - verify per library version.

## References
- Cancellation in managed threads: <https://learn.microsoft.com/dotnet/standard/threading/cancellation-in-managed-threads>
- CA2016 Forward the CancellationToken parameter: <https://learn.microsoft.com/dotnet/fundamentals/code-analysis/quality-rules/ca2016>
- `Task.WaitAsync`: <https://learn.microsoft.com/dotnet/api/system.threading.tasks.task.waitasync>
- `HttpContext.RequestAborted`: <https://learn.microsoft.com/dotnet/api/microsoft.aspnetcore.http.httpcontext.requestaborted>
- EF Core async: <https://learn.microsoft.com/ef/core/miscellaneous/async>
- HttpClient guidelines: <https://learn.microsoft.com/dotnet/fundamentals/networking/http/httpclient-guidelines>
