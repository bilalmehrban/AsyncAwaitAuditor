# Rule-ID map: skill scanner rules and the AsyncAwaitAuditor engine catalogue

The product spec (`docs/05-async-rule-catalogue.md`) numbers rules `ASYNC001`-`ASYNC045`. This skill's scanner uses short prefixed IDs. Findings and the results file carry **both**: `Rule: ASYNC001 (scanner BLK001)`. Use the `ASYNC###` ID as the stable public rule ID and the scanner ID as the discovery source. `scripts/validate-skill.py` fails if a scanner rule is missing here. The machine-readable copy is `rule-id-map.json`.

| Scanner rule | Engine rule(s) | Meaning |
|---|---|---|
| `BLK001` | ASYNC001 | Task.Result access |
| `BLK002` | ASYNC002 | Blocking .Wait() |
| `BLK003` | ASYNC002 | Task.WaitAll/WaitAny |
| `BLK004` | ASYNC003 | GetAwaiter().GetResult() |
| `ASY001` | ASYNC005 | async void |
| `ASY002` | ASYNC017 | async method without await |
| `ASY003` | ASYNC018 | trivial 'return await' (state machine) |
| `ASY004` | ASYNC004 | call result dropped (missing await) |
| `ASY005` | ASYNC004 | Task<Task> / StartNew(async) |
| `ASY006` | ASYNC024 | ContinueWith |
| `ASY007` | ASYNC021 | async lambda bound to void delegate |
| `ASY008` | ASYNC009 | Task returned from using/try scope |
| `ASY009` | ASYNC025 | TaskCompletionSource without RunContinuationsAsynchronously |
| `FF001` | ASYNC004, ASYNC016 | discarded task (_ = ...) |
| `FF002` | ASYNC016 | Task.Run / StartNew result dropped |
| `FF003` | ASYNC016 | ThreadPool/Thread/StartNew background start |
| `FF004` | ASYNC008, ASYNC034 | background work captures request state |
| `CAN001` | ASYNC006 | CancellationToken not forwarded |
| `CAN002` | ASYNC007 | async endpoint without CancellationToken |
| `CAN003` | ASYNC026 | CancellationTokenSource possibly not disposed |
| `CAN004` | ASYNC015 | CancellationToken.None/default with token in scope |
| `CAN005` | ASYNC042 | catch-all around await may swallow cancellation |
| `CAN006` | ASYNC019 | loop ignores available token |
| `CON001` | ASYNC014 | unbounded Task.WhenAll fan-out |
| `CON002` | ASYNC012 | sequential independent awaits |
| `CON003` | ASYNC037 | SemaphoreSlim usage defect |
| `CON004` | ASYNC038 | async/blocking call inside lock |
| `CON005` | ASYNC038 | thread-affine primitive in async method |
| `CON006` | ASYNC039 | Parallel.For/ForEach with I/O or blocking |
| `CON007` | ASYNC044 | static mutable collection |
| `CON008` | ASYNC029 | GetOrAdd with async/blocking factory |
| `CON009` | ASYNC020 | Task.WhenAny usage |
| `POOL001` | ASYNC045 | Task.Run awaited/returned |
| `POOL002` | ASYNC022 | Task.Run around trivial expression |
| `POOL004` | ASYNC023 | LongRunning with async delegate |
| `POOL005` | ASYNC023 | Task.Run parks pool thread on blocking loop |
| `IO001` | ASYNC043 | synchronous file/stream/web I/O |
| `IO002` | ASYNC043 | Thread.Sleep |
| `IO003` | ASYNC043 | synchronous EF/ADO.NET call |
| `IO004` | ASYNC032 | synchronous request body/form access |
| `IO005` | ASYNC036 | new HttpClient() inside method |
| `IO006` | ASYNC033 | request body buffered fully into memory |
| `RES001` | ASYNC010 | using over awaited initializer |
| `RES002` | ASYNC027 | using on writer in async method |
| `RES003` | ASYNC010 | IAsyncDisposable implementation defect |
| `RES004` | ASYNC031 | async delegate passed to WindowsIdentity.RunImpersonated |
| `ENU001` | ASYNC040 | IAsyncEnumerable without [EnumeratorCancellation] |
| `ENU002` | ASYNC011 | sync foreach over async source |
| `ENU003` | ASYNC033 | materialize then filter in memory |
| `ENU004` | ASYNC040 | await foreach without token |
| `LIFE002` | ASYNC016 | BackgroundService.ExecuteAsync shape |
| `LIFE003` | ASYNC034 | HttpContext stored from IHttpContextAccessor |
| `LIFE004` | ASYNC035 | response header set after response write |
| `LIFE005` | ASYNC030 | blocking call in constructor |
| `LIFE006` | ASYNC028 | AsyncLocal<T> declared |

Engine-only rules with no scanner rule (found by semantic tracing, never by regex): `ASYNC013` (shared `DbContext` in parallel tasks), `ASYNC020` beyond `Task.WhenAny` (discarded `WhenAll`/`WhenAny` aggregate), `ASYNC041` (disposable operation leaks a timer or registration).

## Engine implementation

The AsyncAwaitAuditor MCP server confirms these rules by symbol: `ASYNC001`-`ASYNC009`, `ASYNC015`, `ASYNC016`, `ASYNC020`-`ASYNC026`, `ASYNC032`, `ASYNC034`, `ASYNC036`-`ASYNC038`, `ASYNC041`, `ASYNC043`, `ASYNC045` (`ASYNC010`-`ASYNC014`, `ASYNC017`-`ASYNC019`, `ASYNC027`-`ASYNC031`, `ASYNC033`, `ASYNC035`, `ASYNC039`, `ASYNC040`, `ASYNC042`, `ASYNC044` are not implemented). Tools: `find_blocking_calls` (001-003), `find_task_disposition_issues` (004, 005, 016, 020, 021, 025), `trace_cancellation_flow` (006, 007, 015, 026), `analyze_async_disposal` (009, 026, 037, 041), `analyze_task_concurrency` (020, 022, 023, 024, 025, 038, 045), `run_async_audit` and `get_findings` (any profile mix; profiles `Blocking`, `TaskConsumption`, `Cancellation`, `Lifetime`, `Io`, `Concurrency`). Navigation and detail tools: `get_solution_overview`, `find_async_methods`, `trace_async_call_chain`, `analyze_method_async_flow`, `get_finding_details`, `refresh_solution`, `get_engine_diagnostics`, `generate_audit_report`. Engine scope is narrower than the rule name in places: `ASYNC008` covers a captured `DbContext` only; `ASYNC007` is one finding per controller (listing its public async actions with no token parameter, only where a callee has a cancellable overload) plus `CancellationToken.None` passed inside a controller (medium confidence); `ASYNC006` never fires when the callee has no token overload; `ASYNC022` covers only expressions over fields, locals and cheap BCL members; `ASYNC023` covers `Task.Run` over a loop that calls `Thread.Sleep`, `WaitHandle.WaitOne`, `SemaphoreSlim.Wait` or `BlockingCollection.Take/GetConsumingEnumerable` (`TaskCreationOptions.LongRunning` is not flagged); `ASYNC024` is Medium, Low when a scheduler or state argument is passed; `ASYNC038` covers `Monitor.Enter/TryEnter` and `Mutex.WaitOne` with an `await` before the matching release (medium confidence when no release is found); `ASYNC043` covers a sync read of an unbuffered response stream; `ASYNC045` covers an awaited or returned `Task.Run` around already-async work in a controller or a method taking `HttpContext`/`HttpRequest`, and skips lambdas with loops or blocking waits (those are the blocking rules' territory); `ASYNC026` also reports an un-cancelled `WhenAny` + `Task.Delay` timer. Every other rule ID is scanner, Grep or manual only. A missing engine finding is not proof of clean code when the workspace reports compile errors (`workspaceWarning`).

## Profiles

A profile selects rules by engine ID. Run the scanner with the listed scanner IDs, then trace the candidates, and also look for the engine-only rules by hand.

| Profile | Engine rules | Scanner `--rules` | Runs workflow |
|---|---|---|---|
| `blocking` | ASYNC001, ASYNC002, ASYNC003, ASYNC022, ASYNC023, ASYNC030, ASYNC032, ASYNC043, ASYNC045 | `BLK001,BLK002,BLK003,BLK004,POOL001,POOL002,POOL004,POOL005,IO001,IO002,IO003,IO004,LIFE005` | `workflows/async-await-audit.md` |
| `task-lifecycle` | ASYNC004, ASYNC005, ASYNC008, ASYNC009, ASYNC016, ASYNC020, ASYNC021, ASYNC024, ASYNC025, ASYNC041 | `ASY001,ASY004,ASY005,ASY006,ASY007,ASY008,ASY009,FF001,FF002,FF003,FF004,CON009,LIFE002` | `workflows/async-await-audit.md` |
| `cancellation` | ASYNC006, ASYNC007, ASYNC015, ASYNC019, ASYNC026, ASYNC040, ASYNC042 | `CAN001,CAN002,CAN003,CAN004,CAN005,CAN006,ENU001,ENU004` | `workflows/cancellation-audit.md` |
| `concurrency` | ASYNC012, ASYNC013, ASYNC014, ASYNC028, ASYNC029, ASYNC037, ASYNC038, ASYNC039, ASYNC044 | `CON001,CON002,CON003,CON004,CON005,CON006,CON007,CON008,LIFE006` | `workflows/concurrency-audit.md` |
| `disposal` | ASYNC009, ASYNC010, ASYNC011, ASYNC027, ASYNC031, ASYNC041 | `ASY008,RES001,RES002,RES003,RES004,ENU002` | `workflows/focused-audit.md` |
| `aspnetcore` | ASYNC001, ASYNC002, ASYNC003, ASYNC007, ASYNC008, ASYNC013, ASYNC016, ASYNC021, ASYNC030, ASYNC032, ASYNC033, ASYNC034, ASYNC035, ASYNC036, ASYNC043, ASYNC045 | `BLK001,BLK002,BLK003,BLK004,ASY007,FF001,FF002,FF003,FF004,CAN002,POOL001,IO001,IO002,IO003,IO004,IO005,IO006,ENU003,LIFE002,LIFE003,LIFE004,LIFE005` | `workflows/production-risk-audit.md` |
| `full` | all | (no filter) | `workflows/full-solution-audit.md` |
| `changed-files` | all, limited to changed files plus impacted callers and callees | (no filter) | `workflows/focused-audit.md` (changed-files section) |

`ASYNC017` and `ASYNC018` (`ASY002`, `ASY003`) run only in `full`.

Legacy mode aliases: `async` = `blocking` + `task-lifecycle`; `production` = `aspnetcore` with the outage-oriented prioritisation in `workflows/production-risk-audit.md`.
