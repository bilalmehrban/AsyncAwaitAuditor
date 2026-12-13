# Async enumeration and LINQ

Scanner rules: `ENU001`-`ENU004`.

## `IAsyncEnumerable<T>` basics
- Produce with `async IAsyncEnumerable<T> Foo([EnumeratorCancellation] CancellationToken ct = default)` and `yield return`. Consume with `await foreach (var x in source.WithCancellation(ct))`.
- MVC/Minimal APIs can return `IAsyncEnumerable<T>` directly. ASP.NET Core 6+ streams it (System.Text.Json) instead of buffering the whole sequence; on older versions/formatters it may buffer - verify the target version and serializer before claiming streaming.

## Defects

| Defect | Detect | Fix | Severity |
|---|---|---|---|
| Iterator with a `CancellationToken` parameter but no `[EnumeratorCancellation]` - the token passed via `WithCancellation(ct)` is silently ignored | `ENU001` | add the attribute (the compiler reports warning CS8425 for the unattributed token parameter) | Medium |
| `await foreach` in a token-aware method without `.WithCancellation(ct)` and the source expression does not receive the token | `ENU004` | `source.WithCancellation(ct)` or pass `ct` into the producing call | Medium |
| `foreach` over a sync-materialized result of an async source: `foreach (var x in GetAsync().Result)` | `BLK001` | `await foreach` / `await GetAsync()` | High on request paths |
| `foreach (var x in db.Set.AsAsyncEnumerable())` (sync `foreach` over `IAsyncEnumerable` does not compile) / `.ToEnumerable()` helpers from System.Linq.Async that block | `ENU002` | `await foreach` | High if present (sync over async) |
| `await foreach` that `await`s per item inside to I/O when a batched call exists (N+1) | manual | batch (`WhereIn`, `Chunk`) | Medium |
| Materializing then filtering: `var all = await q.ToListAsync(ct); var n = all.Count(x => ...);` or `(await q.ToListAsync()).Count` where the database could filter/count | `ENU003` | push `Where/Count/Any/FirstOrDefault` into the query (`CountAsync`, `AnyAsync`) | Medium (large tables) / Low |
| Large result set loaded via `ToListAsync()` then returned: memory spike, LOH allocations, full-GC pressure | manual (`BigJsonOutput` source scenario) | stream (`IAsyncEnumerable`, `AsAsyncEnumerable()` with a connection that stays open for the duration - trade-off), or paginate (`Skip/Take`/keyset) | Medium |
| Holding a `DbContext`/connection open for the whole duration of a slow consumer of `AsAsyncEnumerable()` | manual | buffer by page or release between batches | Medium |
| Mixing: calling sync LINQ (`.Where`) on an `IAsyncEnumerable` (does not compile) vs `System.Linq.Async` packages - ensure they are referenced and not shadowing `IQueryable` operators | manual | | Low |
| Disposing the enumerator early without `await using`/`await foreach` (manual `GetAsyncEnumerator`) | manual | prefer `await foreach`; or `await using var e = ...` | Medium |
| EF Core: `IAsyncEnumerable` + `Include` + tracking in a long stream pins tracked entities (memory) | manual | `AsNoTracking()` for read-only streams | Low/Medium |

## Async LINQ allocations and round trips
- Each `await` of `ToListAsync`/`FirstOrDefaultAsync` is a database round trip. Repeating it in a loop is N+1 (`await foreach`/`foreach` + query per item). Fix with a single query using `Contains`/joins or explicit batching.
- `Select(async x => ...)` produces `IEnumerable<Task<T>>`; not awaiting it (or enumerating twice) starts the work twice or never awaits it. Materialize once with `ToArray()` before `WhenAll` (see `task-coordination.md`).
- `await Task.WhenAll(...)` over thousands of items creates thousands of tasks and DB commands simultaneously; bound it.

## When not to flag
- A small, bounded sequence (config rows, enum lookups) materialized with `ToListAsync`.
- `ToListAsync` followed by in-memory work that SQL cannot express.
- Sync `foreach` over an already-materialized `List<T>`.

## References
- Async streams tutorial: <https://learn.microsoft.com/dotnet/csharp/asynchronous-programming/generate-consume-asynchronous-stream>
- `EnumeratorCancellationAttribute`: <https://learn.microsoft.com/dotnet/api/system.runtime.compilerservices.enumeratorcancellationattribute>
- EF Core async queries: <https://learn.microsoft.com/ef/core/miscellaneous/async>
- Compiler warning CS8425: <https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-messages/warning-waves>
