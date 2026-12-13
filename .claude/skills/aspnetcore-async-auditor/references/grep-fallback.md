# Grep-only fallback (tier 3)

Use only when neither the AsyncAwaitAuditor MCP server nor Python is available. The .NET engine is the primary path; this file is the zero-install floor. Run each pattern with the Grep tool (ripgrep syntax) over `*.cs`, excluding `bin/`, `obj/`, `*.g.cs`, `*.Designer.cs`, `*.generated.cs`.

Every hit is an **unverified candidate**. Open the file, read the enclosing method, then apply the trace and `false-positive-guardrails.md`. Grep sees lines, not scopes, comments or strings: skip hits inside comments and string literals by eye. Cap confidence at Medium and list "grep-only discovery" under limitations. Rule IDs below are the scanner IDs; map them with `rule-id-map.md`. In the tables `\|` is a Markdown-escaped pipe: pass a plain `|` (alternation) to ripgrep.

## Patterns that find candidates reliably

| Rule | Pattern | Check before reporting |
|---|---|---|
| BLK001 | `\.\s*Result\b` | Receiver is a `Task`/`ValueTask`, not a domain `Result`; task not already awaited or completed |
| BLK002 | `\.\s*Wait\s*\(` | Receiver is a task, not a semaphore, handle or process |
| BLK003 | `Task\s*\.\s*Wait(All\|Any)\s*\(` | Blocking on a task array |
| BLK004 | `GetAwaiter\s*\(\s*\)\s*\.\s*GetResult\s*\(` | Sync-over-async; note the entry point |
| ASY001 | `\basync\s+void\b` | Legitimate only for event handlers with guarded bodies |
| ASY005 | `Task\s*\.\s*Factory\s*\.\s*StartNew\s*\(\s*async\b` | Yields `Task<Task>` |
| ASY006 | `\.\s*ContinueWith\s*\(` | Scheduler and exception shape |
| ASY009 | `new\s+TaskCompletionSource\b` | Missing `RunContinuationsAsynchronously` in the same expression |
| CAN002 | `async\s+Task(<[^>]+>)?\s+\w+\s*\([^)]*\)` | Controller/endpoint method without a `CancellationToken` parameter |
| CAN004 | `CancellationToken\s*\.\s*None\|\bdefault\s*\(\s*CancellationToken\s*\)` | A real token is in scope in the same method |
| CAN005 | `catch\s*(\(\s*Exception\b[^)]*\))?\s*\{?` | Around an `await`, with no `OperationCanceledException` handling |
| CON001 | `Task\s*\.\s*WhenAll\s*\([^)]*\.Select\s*\(` | No visible bound on the fan-out |
| CON003 | `\.\s*WaitAsync\s*\(` near `SemaphoreSlim` | `Release()` in a `finally`; wait outside the `try` |
| CON004 | `\block\s*\(` | Body contains `await`, `.Wait(`, `.Result` or blocking I/O |
| CON006 | `Parallel\s*\.\s*(For\|ForEach)\s*\(` | I/O or blocking inside the body |
| CON007 | `static\s+(readonly\s+)?(Dictionary\|List\|HashSet)<` | Concurrent writers exist |
| CON008 | `\.\s*GetOrAdd\s*\(` | Factory is async or blocking |
| CON009 | `Task\s*\.\s*WhenAny\s*\(` | Losers observed; timers cancelled |
| POOL001 | `Task\s*\.\s*Run\s*\(` | Request-path handler vs bounded CPU work |
| POOL004 | `TaskCreationOptions\s*\.\s*LongRunning` | Delegate is async |
| RES001 | `\busing\s+(var\|[\w<>.]+)\s+\w+\s*=\s*await\b` | Type implements `IAsyncDisposable` |
| ENU001 | `IAsyncEnumerable<[^>]+>\s+\w+\s*\([^)]*CancellationToken` | Parameter lacks `[EnumeratorCancellation]` |
| ENU002 | `foreach\s*\([^)]*\bin\b[^)]*\)` | Source is `IAsyncEnumerable` (use `await foreach`) |
| LIFE003 | `IHttpContextAccessor` | `HttpContext` stored in a field |
| LIFE006 | `AsyncLocal\s*<` | Advisory only |
| RES004 | `RunImpersonated\s*\(\s*[^,]+,\s*async\b` | Needs `RunImpersonatedAsync` |
| IO006 | `StreamReader\s*\(\s*[\w.]*[Rr]equest\s*\.\s*Body\|Request\s*\.\s*Body\s*\.\s*CopyTo` | Large bodies buffered to memory |

## Needs two steps, not one pattern

Grep the call, then read the method.

- **ASY002 / ASY003:** list `async` methods (`\basync\s+(Task\|ValueTask)`), then open them; no `await` in the body is ASY002, a single `return await x;` is ASY003.
- **ASY004:** statements that start with a task-returning call and are neither awaited nor assigned (`^\s*\w+(\.\w+)*Async\s*\(` with no `await`, `var`, `return` or `=` before it).
- **ASY008:** `return` of a task inside `using (` or `try {` in a non-`async` method.
- **CAN001 / CAN006 / ENU004:** methods that have a `CancellationToken` parameter, then calls inside them that omit it.
- **CON002:** two or more consecutive `await` statements with no data dependency.
- **LIFE002 / LIFE005:** `ExecuteAsync` bodies and constructors containing `.Result`, `.Wait(` or `GetResult`.
- **DI lifetimes:** `\.(AddScoped\|AddSingleton\|AddTransient\|AddHostedService\|AddDbContext)\s*[<(]`, then read each registration's constructor dependencies.

## Not discoverable by grep

Do not claim these ran: interface implementations, delegate and lambda flow, call-graph reachability from request roots, task-already-completed analysis, generated-code detection beyond the filename, and anything needing symbol resolution. List them under skipped rules.
