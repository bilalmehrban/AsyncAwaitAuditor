# Workflow: production risk audit

Mode: `production [paths...]`. Focus: patterns that can cause outages, request timeouts, thread-pool starvation, resource exhaustion or process crashes. Read-only for source files. Load: `references/blocking-and-thread-pool-starvation.md`, `references/fire-and-forget.md`, `references/aspnetcore-lifecycle.md`, `references/async-http-and-database-io.md`.

## Risk classes and what to look for

| Class | Signals | Typical rule IDs |
|---|---|---|
| Process crash | `async void`, async lambdas bound to `Action`, `Timer` async callbacks, escaping exceptions from `BackgroundService.ExecuteAsync` | `ASY001`, `ASY007`, `LIFE002` |
| Thread-pool starvation | sync-over-async on request paths, sync I/O (`SaveChanges`, `File.*`, `Thread.Sleep`), `Task.Run` parking threads, blocking in constructors/DI factories/middleware | `BLK*`, `IO*`, `POOL*` |
| Resource exhaustion | `new HttpClient()` per call, unbounded `WhenAll`/`Task.Run` fan-out, undisposed CTS/timers, large buffered bodies (LOH), per-request leaks (`Timer`, `AsyncLocal` captures), connection pinning (HTTP inside a transaction) | `IO005`, `CON001`, `CAN003`, `RES*` |
| Hangs / timeouts | missing timeouts/tokens on outbound calls, abandoned work after client disconnect, loops ignoring tokens, shutdown hangs | `CAN*`, `LIFE002` |
| Silent data loss | fire-and-forget with scoped capture, untracked background work, cancelled writes, unobserved exceptions | `FF*` |
| Deadlock | locks held across blocking waits, thread-affine primitives across `await`, sync context hosts | `CON004`, `CON005`, `BLK*` |

## Steps
1. **Hosting model and load profile.** Which endpoints are hot (public APIs, webhooks, polling)? Is there a rate limiter or queue in front? Note timeouts configured (`HttpClient.Timeout`, Kestrel limits, `HostOptions.ShutdownTimeout`) and `AllowSynchronousIO`.
2. **Scanner** across all rules, then keep only candidates whose root is a request path, hosted loop or per-scope resolution. Everything else is background noise for this mode.
3. **Per-endpoint view.** For the top candidates build the request path: root -> blocking/leaking call. Count blocking calls per request; a request that blocks N times multiplies the starvation effect.
4. **Quantify qualitatively.** Use language like "each concurrent request pins 2 pool threads for the duration of the DB call" rather than invented numbers. If the repository contains metrics/load-test data, cite it; otherwise recommend `dotnet-counters` (`ThreadPool Queue Length`, `ThreadPool Thread Count`) and `dotnet-stack` for confirmation.
5. **Rate** with modifiers from `references/finding-format-and-severity.md`. Production-risk reports lead with Critical/High only; Medium and below go to an appendix table.
6. **Fix proposals** must include a rollout-safe note when behavior changes (queue back-pressure, cancellation changing semantics, bounded concurrency changing latency).
7. **Artifacts:** report with a "Production readiness verdict" paragraph (Ready / Ready with conditions / Not ready) and a table of blockers; plus the inventory.

## Out of scope for this mode
Style-only findings, informational suggestions, test projects, cold startup code.
