# Workflow: remediation (fix mode)

Mode: `fix [F-NNN ...] [paths...]`. The **only** mode that edits files, and only after approval. Default behaviour is **plan-only**: produce the plan in step 1 and stop. Edits start only when the user explicitly approves applying it. Finding IDs typed in the arguments select findings; they do not approve edits.

Policy modes (from the product spec): `plan` (no writes), `apply-approved` (edits after approval), `verify` (targeted re-scan; build and tests only with approval).

## Preconditions
1. A prior audit must exist (`async-audit-report.md`) or one is run first in audit-only mode. Findings are referenced by ID (`F-007`).
2. If the finding list is not given, present the actionable findings (Critical/High first) with one-line fixes and ask which to apply.

## Steps
1. **Plan and ask for approval.** For the selected findings list: files to change, signature/API changes (public API? interface? binary compatibility?), expected behavior changes (exception types, ordering, cancellation semantics), required companion changes (callers, implementations, test doubles, DI registrations), and the test plan. Ask explicitly: "Apply these N changes?" Do not proceed without a yes. Approval for one finding does not cover others. Finding IDs typed in `$ARGUMENTS` only select findings; they are not approval to edit.
2. **Order the work** bottom-up (lowest layer first) so the build stays green after each step: add `CancellationToken` at repositories before services before controllers; add `async` at the lowest sync-over-async wrapper before callers.
3. **Apply the smallest correct change** per finding. Preserve existing behavior and architecture. Do not refactor unrelated code. Never leave `.Result` conversions half-done (a method made async requires its callers to await).
4. **Re-check each fix against the guardrails**: TFM supports the API; DI lifetimes still valid; `ConfigureAwait` conventions of the codebase respected; exceptions that callers catch (`AggregateException`) still handled; interface contracts updated everywhere.
5. **Tests.** Add or update tests where appropriate: a regression test that demonstrates the fixed behavior (e.g., cancellation test using a pre-cancelled token; fire-and-forget replacement test using a fake queue; concurrency bound test with a counting handler; disposal order test). Follow the project's test framework and conventions; if none exists, state it and add only what is practical.
6. **Build and test.** With explicit approval or stated project policy (SKILL.md rule 1b), `dotnet build` the affected projects, then run the affected tests. Without approval, re-run the scanner and say the change is not build-verified. Capture failures; fix or revert the specific change. Never claim success without a green build; state exactly what was built/run.
7. **Report.** Update `async-audit-report.md` statuses (Fixed / Partially fixed / Not fixed + reason) and the inventory; summarize changed files, build/test results, and **unresolved issues** (findings not approved, fixes blocked by contracts, items needing runtime verification).

## Guardrails
- Obey SKILL.md hard rule 6: no blind `.Result`/`.Wait()` to `await` swaps, no blind `Task.WhenAll` (confirm independence, thread-safety and a bound), no `Task.Run` as a fix, no blanket `async Task` conversion. Re-run the independence checklist in `references/task-coordination.md` before parallelizing.
- No new dependencies unless approved separately.
- No changes to files outside the approved findings' blast radius.
- No commits or pushes unless the user asks.
- If a fix turns out to need a design change (e.g., replacing fire-and-forget with a queue + hosted service), present the design and get approval before implementing.
- If behavior preservation is impossible (blocking -> async changes thread usage; adding cancellation changes failure modes), say so and ask.
