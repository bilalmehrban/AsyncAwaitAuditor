# Modern .NET guidance and version matrix

Never recommend an API the target framework lacks. Read the `TargetFramework(s)` of the affected project first (`.csproj`, `Directory.Build.props`, `global.json`). Version facts below come from Microsoft documentation as understood at the time of writing; verify against the docs for the exact target before quoting a version in a finding.

## Version matrix

| Capability | Since | Notes |
|---|---|---|
| `async`/`await`, `Task`, `TaskCompletionSource` | .NET 4.5 / C# 5 | |
| `Task.Run`, `Task.Delay`, `Task.WhenAll/WhenAny` | .NET 4.5 | |
| `ValueTask<T>` | .NET Core 2.0 (struct) | `IValueTaskSource` pooling since Core 2.1/3.0; consume once only (CA2012) |
| `IAsyncEnumerable<T>`, `await foreach`, `await using`, `IAsyncDisposable` | C# 8 / .NET Core 3.0 / .NET Standard 2.1 | Needs `Microsoft.Bcl.AsyncInterfaces` on older TFMs |
| `AllowSynchronousIO = false` default (Kestrel/IIS in-proc) | ASP.NET Core 3.0 | sync body I/O throws |
| `Task.WaitAsync(timeout/ct)` | .NET 6 | replaces hand-written `TimeoutAfter`/`WithCancellation` |
| `Parallel.ForEachAsync` | .NET 6 | bounded async parallelism |
| `PeriodicTimer` | .NET 6 | async timer loop |
| `CreateAsyncScope` | .NET 6 (Microsoft.Extensions.DependencyInjection 6) | |
| `BackgroundService` unhandled exception stops host | .NET 6 | `BackgroundServiceExceptionBehavior` |
| `Enumerable.Chunk` | .NET 6 | batching |
| Minimal APIs (`CancellationToken` parameter binding) | .NET 6 | |
| `ConfigureAwaitOptions`, `CancellationTokenSource.CancelAsync`, `TimeProvider` | .NET 8 | `Task.Delay(TimeSpan, TimeProvider, ct)` for testability |
| `Task.WhenEach` | .NET 9 | |
| `System.Threading.Lock` dedicated lock type | .NET 9 / C# 13 | still sync; no `await` inside |
| `HybridCache` | .NET 9 (package `Microsoft.Extensions.Caching.Hybrid`) | stampede protection; verify package availability for older targets |

## ConfigureAwait
The source repository's `ConfigureAwait` section is "TBD"; use Microsoft guidance (<https://devblogs.microsoft.com/dotnet/configureawait-faq/>):
- ASP.NET Core application code (controllers, services, middleware): no `SynchronizationContext`, so `ConfigureAwait(false)` has no deadlock-avoidance effect and no required presence. Do **not** report missing `ConfigureAwait(false)` in ASP.NET Core app code (CA2007 is off by default for good reason).
- Libraries that may be consumed by UI, legacy ASP.NET, Blazor Server or tests: `ConfigureAwait(false)` on every await is the recommended practice (avoid context hops and deadlocks). Report omissions in shared libraries as Low/Informational.
- `ConfigureAwait(false)` does not make blocking safe; blocking remains starvation.
- After `ConfigureAwait(false)` code must not rely on the captured context (`HttpContext.Current` in legacy ASP.NET, UI controls).
- .NET 8 `ConfigureAwaitOptions.SuppressThrowing`/`ForceYielding` are specialized; do not recommend casually.

## Hosting model checklist (affects severity)
1. ASP.NET Core (Kestrel/IIS in-process/HTTP.sys): no sync context. Starvation, not context deadlock.
2. Legacy ASP.NET (`System.Web`, .NET Framework): sync context present; `.Result`/`.Wait()` can deadlock; `HttpContext.Current` is context-bound.
3. Blazor Server: circuit sync context; blocking in components can deadlock/freeze the circuit.
4. Blazor WebAssembly: single-threaded runtime; blocking waits deadlock (mostly) - report High.
5. Azure Functions (isolated): ASP.NET Core integration; in-process model differs - check.
6. WPF/WinForms/MAUI: UI sync context; `async void` event handlers legitimate.
7. Console/worker/library: depends on the host; no context by default.
8. Test projects: xUnit v2 installs a sync context for tests; blocking in tests can deadlock; do not audit tests with production severities (Informational).

## Preferred modern replacements
| Old/hand-rolled | Prefer |
|---|---|
| `Task.WhenAny(task, Task.Delay(t))` timeout | `await task.WaitAsync(t, ct)` (.NET 6+) |
| `Timer` + `async void` callback | `PeriodicTimer` inside `BackgroundService` |
| `Task.Run` fire-and-forget | bounded `Channel<T>` + `BackgroundService` |
| `Parallel.ForEach` over I/O | `Parallel.ForEachAsync` with `MaxDegreeOfParallelism` |
| `ConcurrentDictionary<K, Task<V>>` cache | `HybridCache`/`IMemoryCache.GetOrCreateAsync` |
| `lock` object in .NET 9+ code | `System.Threading.Lock` (sync only) |
| `new HttpClient()` | `IHttpClientFactory` / typed clients |
| `Thread.Sleep` in async code | `await Task.Delay(ms, ct)` |
| `BlockingCollection<T>` consumer on a pool thread | `Channel<T>` + `await foreach` |
| manual `CancellationTokenSource` + `Register` plumbing | linked tokens + `WaitAsync` |

## Analyzer-assisted verification (Roslyn-based, cheap, deterministic)
Prefer compiler/analyzer output to regex wherever possible:
- Compiler: **CS4014** (unawaited call in async method), **CS1998** (async method lacks await), **CS8425** (missing `[EnumeratorCancellation]`).
- .NET analyzers (enable via `AnalysisLevel`/`.editorconfig` severity): **CA2016** forward `CancellationToken`, **CA1849** call async method when in async method, **CA2012** use `ValueTask` correctly, **CA2247** TCS argument, **CA2007** `ConfigureAwait` (libraries only), **CA2008** pass a `TaskScheduler`, **CA1001**/**CA2000** disposal (noisy).
- `Microsoft.VisualStudio.Threading.Analyzers` (VSTHRD): **VSTHRD002** sync waits, **VSTHRD100** `async void`, **VSTHRD101** async delegates, **VSTHRD103** call async when in async, **VSTHRD110** observe async call result, **VSTHRD200** `Async` suffix naming. Suggest adding it; do not add packages in audit mode.
- Example read-only run (writes only `bin/obj`; tell the user): `dotnet build <sln> -p:AnalysisMode=All -p:TreatWarningsAsErrors=false -v:q` then filter output for the IDs above. If the build fails for unrelated reasons, record that as a limitation instead of guessing.

## References
- ConfigureAwait FAQ: <https://devblogs.microsoft.com/dotnet/configureawait-faq/>
- .NET code analysis quality rules: <https://learn.microsoft.com/dotnet/fundamentals/code-analysis/quality-rules/>
- vs-threading analyzers: <https://microsoft.github.io/vs-threading/analyzers/index.html>
- What's new in .NET (per-version): <https://learn.microsoft.com/dotnet/core/whats-new/>
- ASP.NET Core best practices: <https://learn.microsoft.com/aspnet/core/fundamentals/best-practices>
- Task-based asynchronous pattern: <https://learn.microsoft.com/dotnet/standard/asynchronous-programming-patterns/task-based-asynchronous-pattern-tap>
