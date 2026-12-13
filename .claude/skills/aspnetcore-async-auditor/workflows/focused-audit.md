# Workflow: focused audit

Mode: `audit <path...>`. Example: `/aspnetcore-async-auditor audit src/MyProject/Services`.
Scope: the given files, directories, projects or class/namespace names. Read-only for source files.

## Changed-files profile (`changed-files`)
Scope is the files changed against a base (default `HEAD~1`, or the base the user gives) from read-only `git diff --name-only`. Do not audit only changed lines: add the changed methods, their callers and callees on async paths, interface and override implementations, cancellation producers and sinks, and resource-ownership boundaries. Record in the report exactly which edges were followed and where traversal stopped.

## Scope resolution
1. Expand each argument: file -> that file; directory -> all `*.cs` recursively (excluding `bin`, `obj`, generated, and test dirs unless named); project name/`.csproj` -> that project's sources; type or namespace -> its files (semantic lookup, e.g. `find_symbol`).
2. Echo the resolved scope (file count) in the first line of the report; an empty scope is an error - ask for a valid path.

## Steps
1. **Orient narrowly:** TFM and hosting model of the containing project(s); DI registrations for types in scope.
2. **Discover:** `python scripts/scan-antipatterns.py <path...> --format json` (the scanner accepts several paths).
3. **Trace outward, not just inward.** The defect often lives in callers/callees *outside* the scope. For each in-scope candidate run the full ten-step trace; callers and callees outside the scope are analyzed **only as needed** to determine severity and to place the root cause. Report findings whose *root cause* is in scope; list out-of-scope involvement under "Also affects" (do not produce separate out-of-scope findings unless the user asked to widen).
4. **Apply all categories** (async/await, cancellation, concurrency, thread pool, resource management, lifecycle, I/O) unless the user also named a focus.
5. **Artifacts:** write `async-audit-report.md` and `async-audit-inventory.md` with sections 1-9; in "Audit scope and methodology" state exactly what was in scope and what was only traced through. In "Unanalyzed areas" list the callers/callees followed only partially.
6. **Chat summary** as in the full workflow.

## Guidance
- Prefer depth over breadth: a handful of fully traced findings beat a long list.
- If scope is a single class with an interface, include its implementations/decorators when the interface contract (signature, token parameter) is part of the issue.
- If the scope contains only helper/infrastructure code, say that lifecycle severity depends on callers and show the top callers.
