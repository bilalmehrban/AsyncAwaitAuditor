# Test scenarios

Fixtures live in `tests/fixtures/*.cs.txt`. The `.txt` suffix keeps SDK-style projects from compiling them. Copy one to `.cs` to compile-check it.

Two layers of test:

1. **Scanner layer (automated).** `python -I scripts/validate-skill.py` scans each fixture and compares against `tests/expected-rules.json`. This proves discovery works and that the clean fixture stays clean.
2. **Audit layer (manual or agent-run).** Run the skill on a fixture and compare the produced finding with `tests/expected-findings.md`. This proves the 10-step trace, severity, nature label, confidence and fix quality. The scanner only nominates candidates, so this layer is where false positives are rejected.

Run a single fixture:

```powershell
python -I scripts/scan-antipatterns.py tests/fixtures/S01_BlockingResultController.cs.txt --ext .txt --format md
```

| ID | Fixture | Scenario | Scanner rule(s) that must fire |
|----|---------|----------|--------------------------------|
| S01 | `S01_BlockingResultController.cs.txt` | `.Result` in a controller action | BLK001 |
| S02 | `S02_WaitInService.cs.txt` | `.Wait()` in a service reached from a controller | BLK002 |
| S03 | `S03_MissingAwaitController.cs.txt` | Missing `await` in a controller (task dropped, errors lost) | ASY002, ASY004 |
| S04 | `S04_FireAndForgetScopedService.cs.txt` | Fire-and-forget inside a scoped service capturing a scoped `DbContext` | FF001, FF004 |
| S05 | `S05_CancellationThreeLayers.cs.txt` | Request token dropped across controller, service, repository | CAN001 |
| S06 | `S06_SequentialHttpCalls.cs.txt` | Independent HTTP awaits executed sequentially | CON002 |
| S07 | `S07_UnboundedWhenAll.cs.txt` | `Task.WhenAll` over an unbounded input | CON001 |
| S08 | `S08_SemaphoreMisuse.cs.txt` | `SemaphoreSlim` wait inside `try`, release not guaranteed or mismatched | CON003 (x3) |
| S09 | `S09_LockHeldAsync.cs.txt` | Async method holding a `lock`/`Monitor` across work | CON004, CON005, BLK001 |
| S10 | `S10_BadAsyncDisposable.cs.txt` | Faulty `IAsyncDisposable` (wrong return type, blocking `Dispose`, sync `using` over an async-disposable) | RES001, RES003 (x2), BLK004 |
| S11 | `S11_TaskRunInHandler.cs.txt` | `Task.Run` wrapping work in a request handler | POOL001 (x2), POOL002 |
| S12 | `S12_CorrectAsync.cs.txt` | **Correct** implementation. Must not be flagged. | none (only `likely_safe`-flagged BLK001 hints) |
| S13 | `S13_Misc.cs.txt` | One defect per remaining scanner rule (grab bag) | ASY001-009, CAN001-006, CON006-009, ENU001-004, FF002/003, IO001-005, LIFE002-004, POOL004/005, RES002, BLK001/003 |
| S14 | `S14_LegitimatePatterns.cs.txt` | Legitimate patterns the scanner still surfaces; verification must dismiss or downgrade them | hints flagged `event_handler` / `likely_safe` |

## Pass criteria

- **Recall:** every `must_flag` rule in `expected-rules.json` appears at least the stated number of times.
- **Precision:** no `must_not_flag` rule appears; S12 has no candidate lacking the `likely_safe` flag.
- **Audit layer:** for each of S01-S11, the report contains exactly one finding per seeded defect with the severity, nature and confidence in `expected-findings.md`. For S12 the report contains zero findings. For S14 the report contains zero Confirmed defects; surviving items are Informational at most.
- **Fix quality:** no suggested fix is a blind `.Result` to `await` swap, blind `WhenAll`, or blind `Task.Run`. Each fix names the context (caller chain, DI lifetime, cancellation source) that justifies it.

## Adding a scenario

1. Add a new `Sxx_Name.cs.txt` under `tests/fixtures/` with one seeded defect and a comment-free, compilable body.
2. Add an entry to `tests/expected-rules.json`.
3. Add an expected finding to `tests/expected-findings.md`.
4. Run `python -I scripts/validate-skill.py`.

## Scenario coverage

`tests/scenario-coverage.json` maps every section and sample controller of the source repository (45 rows) to engine rules, scanner rules, a reference file and fixtures. The validator fails if a referenced rule, file or fixture is missing, or if a scanner-backed row's rule does not fire in its fixture. Human-readable copy: `docs/16-scenario-coverage.md` in the product spec.
