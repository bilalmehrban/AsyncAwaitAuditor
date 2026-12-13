# Workflow: trace

Mode: `trace <symbol or F-NNN>`. Read-only. Answers one question: where does this async flow break, and what depends on it?

## Steps
1. Resolve the target: a fully-qualified method name (`Namespace.Type.Method`), `Type.Method`, a `path:line`, or a finding ID from an existing `async-audit-report.md`. If several symbols match, list them and ask.
2. Follow `references/call-chain-tracing.md`: callers up to a root (endpoint, hosted service, event, test), callees down to the leaf I/O call. Use a Roslyn MCP tool (`find_callers`, `find_implementations`) when available; include interface and override dispatch and name every unresolved edge.
3. For each hop record how the task is consumed (awaited, returned, stored, discarded) and where cancellation tokens enter, are forwarded, dropped or replaced. Name the **first broken edge**.
4. Note DI lifetime and hosting model at the root, and exception flow to the first handler.
5. Output in chat (no files unless asked): the path as `A -> B -> C`, the first broken edge, unresolved edges, and the confidence that follows from them. Offer `fix` or a focused audit if a defect is found.
