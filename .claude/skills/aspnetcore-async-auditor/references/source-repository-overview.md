# Source repository overview and attribution

## Foundational source

- Repository: <https://github.com/davidfowl/AspNetCoreDiagnosticScenarios> (author: David Fowler and contributors)
- Inspected commit: `bcc7ca394eeb7113da6b3071f738ee5361b67db3` (shallow clone, 2026-12-13)
- Permalink base used in this skill: `https://github.com/davidfowl/AspNetCoreDiagnosticScenarios/blob/bcc7ca394eeb7113da6b3071f738ee5361b67db3/`

Files in the repo and how this skill uses them:

| Repo file | Content | Used in |
|---|---|---|
| `AsyncGuidance.md` (~55 KB) | General async guidance + "Scenarios" section | all `async-*`, `blocking-*`, `fire-and-forget`, `cancellation-*`, `task-coordination`, `concurrency-*` references |
| `AspNetCoreGuidance.md` (~18 KB) | ASP.NET Core request-lifecycle and I/O pitfalls | `aspnetcore-lifecycle`, `async-http-and-database-io`, `fire-and-forget` |
| `HttpClientGuidance.md` | `WebClient` vs `HttpClient` | `async-http-and-database-io` |
| `Guidance.md`, `README.md` | Index pages | not reproduced |
| `Gotchas.md` | Effectively empty at this commit | not used |
| `Scenarios/` (runnable sample app) | Controllers named after scenarios, e.g. `AsyncOperationController`, `FireAndForgetController`, `CancelAsyncOperationController`, `HttpClientController`, `BigJsonInputController`, `BigJsonOutputController`, `HighCpuController`, `MemoryLeakController`, `AsyncFactoryController`, `EmphemeralOperationController`, `AsyncVoidController` | scenario-name mapping below |

## Licensing and attribution (read before redistributing)

- **No `LICENSE` file exists in the repository at the inspected commit.** Absent an explicit license, the author's copyright applies by default. This skill therefore does **not** mirror the repository's text.
- The reference files contain: original scenario/section names (as pointers), condensed paraphrases of the explanations, **short reconstructed minimal examples** of each problematic/recommended pattern (written for this skill in the same shape as the source), and a deep link to the exact section in the source for the full original text.
- Every reference entry carries a `Source:` link. Keep the links when editing. If the skill is redistributed publicly, ask the repository owner about a license grant or drop the closest-to-verbatim snippets.
- Microsoft Learn content is only linked, never copied.

## Where this skill deliberately deviates from the source

The source is opinionated, partly dated (several samples target ASP.NET Core 2.x/3.x), and sometimes labels a half-fix as GOOD. The auditor must not parrot it.

| Source position | Auditor position | Why |
|---|---|---|
| "Prefer `async`/`await` over directly returning `Task`" | Eliding `async`/`await` on a trivial pass-through is **not** a defect. Returning a task from inside `using`/`try`/`catch`/`lock` **is** a defect. | The source itself notes the perf trade-off; the correctness line is scope-sensitive. See `async-await-antipatterns.md`. |
| `Task.Run(BackgroundOperationAsync)` listed as GOOD fix for `async void` controller | Only a partial fix: exceptions become unobserved, work is untracked at shutdown. Recommend `Channel<T>` + `BackgroundService`. | See `fire-and-forget.md`. |
| `_ = DoAsyncPing()` in `Timer` callback listed as GOOD | Acceptable only with a `try/catch` inside the task; prefer `PeriodicTimer` inside a `BackgroundService`. | Exceptions otherwise surface only via `TaskScheduler.UnobservedTaskException` on a GC finalizer. |
| `PeriodicTimer` sample starts `Task.Run` from a constructor | Do not copy: untracked, no cancellation, `// TODO: Handle exceptions`. | Use `BackgroundService.ExecuteAsync(stoppingToken)`. |
| Sync `HttpRequest.Body` read "blocks" | On ASP.NET Core 3.0+ the default is `AllowSynchronousIO = false`, so the call **throws** unless enabled. Blocking/starvation only applies where it was re-enabled. | Verify `AllowSynchronousIO` in the project before rating. |
| "Deadlocks" via `.Result` | ASP.NET Core has no `SynchronizationContext`; classic deadlock does not occur there. It can still occur in UI apps, legacy ASP.NET (`System.Web`), Blazor Server, some test runners and any custom context. | Severity must follow the actual hosting model. |
| `ConfigureAwait` section is "TBD" | Use Microsoft guidance (`modern-dotnet-guidance.md`). | Source has no content. |

## Scenario-name index (source section -> skill reference)

| Source scenario / section | Reference file |
|---|---|
| Asynchrony is viral | `async-await-antipatterns.md` |
| Async void | `async-await-antipatterns.md`, `fire-and-forget.md` |
| Prefer Task.FromResult over Task.Run for pre-computed or trivially computed data | `blocking-and-thread-pool-starvation.md` |
| Avoid using Task.Run for long-running work that blocks the thread | `blocking-and-thread-pool-starvation.md` |
| Avoid using Task.Result and Task.Wait | `blocking-and-thread-pool-starvation.md` |
| Prefer await over ContinueWith | `async-await-antipatterns.md` |
| Always create TaskCompletionSource<T> with TaskCreationOptions.RunContinuationsAsynchronously | `async-await-antipatterns.md` |
| Always dispose CancellationTokenSource(s) used for timeouts | `cancellation-propagation.md` |
| Always flow CancellationToken(s) to APIs that take a CancellationToken | `cancellation-propagation.md` |
| Cancelling uncancellable operations | `cancellation-propagation.md` |
| Always call FlushAsync on StreamWriter(s) or Stream(s) before calling Dispose | `async-resource-management.md` |
| Prefer async/await over directly returning Task | `async-await-antipatterns.md` |
| AsyncLocal<T> | `concurrency-and-synchronization.md` |
| ConfigureAwait | `modern-dotnet-guidance.md` |
| Timer callbacks | `fire-and-forget.md` |
| Implicit async void delegates | `async-await-antipatterns.md` |
| ConcurrentDictionary.GetOrAdd | `concurrency-and-synchronization.md` |
| Constructors | `async-await-antipatterns.md` |
| WindowsIdentity.RunImpersonated | `async-resource-management.md` |
| ASP.NET Core Guidance: sync Read/Write on Request/Response bodies, ReadFormAsync, large bodies, buffered reads | `async-http-and-database-io.md` |
| ASP.NET Core Guidance: IHttpContextAccessor, HttpContext threading, after-request use, background capture, captured services, headers after start | `aspnetcore-lifecycle.md` |
| HttpClientGuidance: WebClient | `async-http-and-database-io.md` |
| Scenarios/`FireAndForgetController` (variants 1-5) | `fire-and-forget.md` |
| Scenarios/`AsyncOperationController` (blocking 1-7, async-over-sync 8-9, legacy 11-12) | `blocking-and-thread-pool-starvation.md` |
| Scenarios/`CancelAsyncOperationController`, `CancelLegacyOperationController` | `cancellation-propagation.md` |
| Scenarios/`HttpClientController` | `async-http-and-database-io.md` |
| Scenarios/`BigJsonInput/OutputController`, `MemoryLeakController` | `async-http-and-database-io.md` |
| Scenarios/`HighCpuController` | `blocking-and-thread-pool-starvation.md` |
| Scenarios/`AsyncFactoryController`, `EmphemeralOperationController` | `async-await-antipatterns.md`, `async-resource-management.md` |

## Authoritative supplements (linked, not copied)

- ASP.NET Core best practices: <https://learn.microsoft.com/aspnet/core/fundamentals/best-practices>
- Task-based asynchronous pattern: <https://learn.microsoft.com/dotnet/standard/asynchronous-programming-patterns/task-based-asynchronous-pattern-tap>
- Asynchronous programming in C#: <https://learn.microsoft.com/dotnet/csharp/asynchronous-programming/>
- Debug ThreadPool starvation: <https://learn.microsoft.com/dotnet/core/diagnostics/debug-threadpool-starvation>
- Hosted services: <https://learn.microsoft.com/aspnet/core/fundamentals/host/hosted-services>
- Full list per topic is in each reference's `References` section; versions in `modern-dotnet-guidance.md`.
