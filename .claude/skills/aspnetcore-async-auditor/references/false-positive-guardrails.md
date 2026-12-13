# False-positive guardrails

Accuracy beats volume. Before reporting any candidate, check it against this list. If a guardrail applies, drop the finding or downgrade it and say why. Every pattern below was chosen because a regex-level scan flags it and a runtime engineer would not.

## Do not flag (or downgrade to Informational)

| Candidate | Why it is usually fine | What would change the verdict |
|---|---|---|
| `.Result` / `.GetAwaiter().GetResult()` on a task already awaited or completed (`await Task.WhenAll(a, b); a.Result`; `task.IsCompletedSuccessfully ? task.Result : ...`) | Reading a completed task does not block | Task not provably complete at that point |
| `.Result` that is not a `Task` property: `ActionResult.Result`, `ObjectResult`, `HttpResponse`..., `Lazy`/custom DTO `Result` field, `ValueTuple` names | Type is not a task | Resolve the receiver type before reporting |
| `.Wait()` on `ManualResetEventSlim`/`CountdownEvent`/`Barrier` on a dedicated thread; `Task.Wait` in `Main` of a console tool, test fixtures, one-time startup | No request-path starvation | It is on a request path or in a loop under load |
| Blocking calls at **startup/migration/seeding**, CLI, design-time EF factory | One-time cost | Called per request or per scope resolution |
| `async void` for UI/event handlers with guarded bodies; `async void` test helpers framework-defined | Delegate type is `void` by contract | Body can throw outside a try/catch on a server path |
| `Task<T> Foo() => inner.FooAsync();` (elided state machine) | Valid optimization | `using`/`try`/`lock`/`AsyncLocal` inside (that is `ASY008`) |
| `async` method that returns `Task.CompletedTask` / awaits nothing **because it implements an async interface** | Signature is dictated by contract | It performs blocking work disguised as async (report as async-over-sync) |
| `_ = SomeAsync()` in `Program.cs` for an app-lifetime task that has its own exception handling | Deliberate | No try/catch, or it captures request state |
| `Task.Run(() => cpuWork)` in a **background worker** with bounded concurrency; in a UI app to keep the UI responsive | Offloading CPU work off a thread that must stay responsive | Inside a request handler for throughput |
| `Thread.Sleep` in a dedicated `Thread` or test | No pool thread consumed | In `async` request code |
| Sequential awaits that are dependent or share a `DbContext`/transaction | Must be sequential | Independent calls to different services with real latency |
| Missing `CancellationToken` on an internal one-shot method that does no I/O | No cancellation opportunity | Real I/O on a request path |
| `CancellationToken.None` in payment/outbox/audit/cleanup/`finally` paths | Intentionally non-cancellable | Undocumented on a cancellable read path |
| Missing `ConfigureAwait(false)` in ASP.NET Core application code | No sync context | Reusable library consumed by UI/legacy hosts |
| `using` (not `await using`) for a type that is `IDisposable` only, or `MemoryStream` | Correct | Type is `IAsyncDisposable` and dispose does I/O |
| `ToListAsync()` on a small bounded set | Fine | Unbounded table; filtering afterwards in memory |
| Sync `File.*`/`StreamReader` in tools/startup; sync API where no async exists; CPU-bound loops | Not I/O-bound | Request path with real file/network I/O |
| `Request.Form` after `ReadFormAsync` or inside MVC action with bound form data | Already read | Direct first access in middleware/raw endpoints |
| `static readonly Dictionary<,>` populated once in a static constructor, never mutated | Immutable after init | Mutation after startup |
| Fields on scoped/transient instances accessed by one request flow | Not shared | Registered singleton or static |
| `Task.WhenAll` over a handful of independent calls | Fine | Items scale with data size (unbounded) |
| `catch (Exception)` that logs and **rethrows**, or filters out `OperationCanceledException` | Fine | Swallows cancellation and continues |
| `lock` around a tiny CPU-only critical section | Correct primitive | Contains I/O or async calls |
| Test projects (`*.Tests`, `*.IntegrationTests`), samples, `bin/obj`, generated code, migrations | Not production paths | The user asked to audit them |

## Do not recommend
- Replacing a blocking call by `await` without checking the **caller chain** can be made async (interface contracts, overrides of sync framework methods such as `Dispose`, `Equals`, property getters, constructors, `IConfigurationProvider.Load`, `Stream.Read` overrides).
- `Task.WhenAll` without checking independence/shared `DbContext`/rate limits.
- `Task.Run` as a "fix" for blocking or as a way to make sync code awaitable.
- `ConfigureAwait(false)` in ASP.NET Core app code.
- Async APIs for CPU-bound or in-memory operations.
- Converting every `Task`-returning pass-through to `async/await`, or every `async/await` pass-through to direct return, as churn.
- Changing public signatures (adding `async`, `CancellationToken`) without noting API/binary compatibility.
- `ValueTask` on public APIs by default (consumption restrictions); only for proven hot paths.
- New dependencies in audit mode.

## Confidence calibration

| Confidence | Meaning | Examples |
|---|---|---|
| Confirmed | Fully traced; behavior is determined by language/runtime rules, no external data needed | `async void` action on a request path; `.Result` on an incomplete task on a controller path; `using` + returned task |
| High | Fully traced, but one runtime fact assumed from conventions | `.Result` on request path (assuming load); missing token where the callee has a token overload |
| Medium | Chain partially traced or depends on configuration/registration not fully verified | DI lifetime inferred from naming; unseen interface implementation |
| Low | Pattern match with unresolved context | dynamic dispatch, external assembly, reflection |

If Confidence would be Low and severity would be High or Critical, **verify more** or report as "Potential defect requiring runtime context" with the specific missing fact. Never report an unverifiable candidate as Confirmed.

## Self-check before emitting a finding
1. Did I resolve the receiver's type (not guess from `.Result`)?
2. Did I trace to a root and classify the lifecycle?
3. Is the fix valid for this TFM and these callers?
4. Would a senior reviewer agree this is a defect and not a style preference?
5. Is the severity justified by *this* code's load profile, not by the worst case in the abstract?
6. Is there a duplicate finding at another hop of the same chain? (Merge: one finding at the first failing hop.)
