# Workflow: cancellation audit

Mode: `cancellation [paths...]`. Focus: cancellation-token propagation through the whole call chain. Read-only for source files. Load: `references/cancellation-propagation.md`, `references/aspnetcore-lifecycle.md`, `references/async-enumeration.md`.

## Steps
1. **Identify token roots.** Request roots: MVC actions with a `CancellationToken` parameter, Minimal API handlers with the parameter, middleware using `context.RequestAborted`, hubs (`Context.ConnectionAborted`). Hosted roots: `stoppingToken`, `IHostApplicationLifetime.ApplicationStopping`. Also note roots that *should* have a token but do not (async I/O actions without one: `CAN002`).
2. **Build the chain graph for each root** with `find_callers`/`find_references`/`find_implementations`: root -> services -> repositories -> clients -> library call. Include interface and implementation signatures and decorators/mediator behaviors.
3. **Walk each chain top-down.** At every hop record: accepts a token? forwards it to the next hop? Stop at the **first break** (no parameter, not passed, replaced by `None`/`default`, wrong token, new unlinked CTS). One finding per first break; list upstream frames as affected callers and downstream frames as unreachable-by-cancellation.
4. **Check the library call at the bottom** for a token overload on the library version in use (EF `...Async(ct)`, `HttpClient.*Async(..., ct)`, `Stream.*Async`, Azure SDK, `Task.Delay`, `SemaphoreSlim.WaitAsync`, `Channel`). Libraries without token support (e.g. StackExchange.Redis): recommend `WaitAsync(ct)` and state the limitation.
5. **Scanner:** `python scripts/scan-antipatterns.py <root> --rules CAN,ENU,LIFE --format json`. `CAN001` hits are *candidates*: confirm the call actually has a token overload and that forwarding is intended.
6. **Intentional non-cancellation:** payment capture, outbox/audit writes, cleanup in `finally`, compensation, flush on shutdown. Keep them; require a comment/justification, otherwise report as an "undocumented" finding (typically Low, per the rubric).
7. **Lifetime and handling:** CTS disposal (`CAN003`), linked sources, `RequestAborted` passed to background work (typically High, subject to rubric modifiers and confidence), loops ignoring tokens (`CAN006`, typically High in hosted services, subject to the rubric), `catch (Exception)` swallowing `OperationCanceledException` (`CAN005`), client-abort logged as error.
8. **Async enumeration:** `[EnumeratorCancellation]`, `WithCancellation` (`ENU001`, `ENU004`).
9. **Fix ordering:** propose bottom-up: add `CancellationToken cancellationToken = default` at the lowest layer, forward it, then thread upward; list every interface/implementation/test double that must change; note binary-compatibility impact for public APIs.
10. **Artifacts:** report + inventory; add a per-root "token flow" table (`Root | Hops accepting token | First break | Finding`) in section 7 of the report.

## Do not report
- Missing token on internal CPU-only methods or on trivial in-memory async completions.
- `CancellationToken.None` on intentionally non-cancellable work with justification.
