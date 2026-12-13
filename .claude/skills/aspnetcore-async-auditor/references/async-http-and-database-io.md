# Async HTTP, database and external I/O

Scanner rules: `IO001`-`IO006`, `ENU003`. `SRC/` = `https://github.com/davidfowl/AspNetCoreDiagnosticScenarios/blob/bcc7ca394eeb7113da6b3071f738ee5361b67db3/`.

## Request/response body I/O (ASP.NET Core Guidance)
- **Avoid using synchronous Read/Write overloads on HttpRequest.Body and HttpResponse.Body** (`SRC/AspNetCoreGuidance.md#avoid-using-synchronous-readwrite-overloads-on-httprequestbody-and-httpresponsebody`). `new StreamReader(Request.Body).ReadToEnd()` is sync-over-async because the server has no synchronous socket read. On ASP.NET Core 3.0+ the default `AllowSynchronousIO=false` makes this **throw** (`InvalidOperationException: Synchronous operations are disallowed`) rather than starve; if the project set it to `true` (search `AllowSynchronousIO`), it is a starvation risk and a config smell. Fix: `await reader.ReadToEndAsync()` or better, stream-deserialize (`JsonSerializer.DeserializeAsync(Request.Body, ct)`).
- **Prefer using HttpRequest.ReadFormAsync() over HttpRequest.Form** (`#prefer-using-httprequestreadformasync-over-httprequestform`). `Request.Form` performs sync-over-async on first access; reading it after `ReadFormAsync` has run is safe (cached). Note MVC model binding already reads the form asynchronously, so `Request.Form` inside an action that binds form data is usually fine - verify before flagging (false-positive trap).
- **Avoid reading large request bodies or response bodies into memory** (`#avoid-reading-large-request-bodies-or-response-bodies-into-memory`): single allocations of ~85,000 bytes or more land on the Large Object Heap (collected with gen2; costly). Stream with `CopyToAsync`, `PipeReader`, `JsonSerializer.DeserializeAsync/SerializeAsync`, `IAsyncEnumerable<T>`. Source scenarios `BigJsonInputController`/`BigJsonOutputController` compare buffered string, manual buffered, unbuffered-bad, unbuffered-good and System.Text.Json variants; `MemoryLeakController` shows 5 MB strings cached forever in a static dictionary.
- **Use buffered and synchronous reads and writes as an alternative** (`#use-buffered-and-synchronous-reads-and-writes-as-an-alternative-to-asynchronous-reading-and-writing`): for serializers that only offer sync APIs (e.g. Newtonsoft `JsonSerializer` on a stream), buffer into memory first, then run the sync serializer - bounded by a size limit (DoS risk otherwise). Do not "fix" such code by enabling `AllowSynchronousIO`.

## HttpClient
- **`HttpClientGuidance` / WebClient**: `WebClient` and `HttpWebRequest` are legacy sync/APM APIs; use `HttpClient` (`SRC/HttpClientGuidance.md`). `IO001`.
- **Instance lifetime** (`HttpClientController`: `httpclient-1` worse, `-2` bad, `-3` good): `new HttpClient()` per call (or per `using`) exhausts sockets and ignores DNS changes; use `IHttpClientFactory`/typed clients or a shared `SocketsHttpHandler { PooledConnectionLifetime = ... }`. `IO005`.
- **Timeouts**: default 100 s; configure `HttpClient.Timeout` (or Polly/Resilience handlers) at registration and pass the request's `CancellationToken` per call (source `cancellation-3`: timeout configured once in `Startup`). Do not create a CTS per call only to set a timeout (needs disposal - `cancellation-propagation.md`).
- **Streaming responses**: `GetAsync(url)` buffers the whole body by default; for large payloads use `HttpCompletionOption.ResponseHeadersRead` and stream, disposing the response when done. `GetStringAsync` of a large payload loads it all.
- **Sync wrappers**: `client.GetStringAsync(url).Result` / `client.Send(...)` (sync `Send` exists on .NET 5+ but blocks) on request paths - report as `BLK001`.
- Sequential independent outbound calls: see `task-coordination.md` (outbound HTTP to different hosts is the safest parallelization case; mind the target's rate limits).

## Entity Framework Core / ADO.NET (`IO003`, `ENU003`)
- Request/worker paths: `SaveChanges()`, `ToList()`, `First()`, `Find()`, `Count()`, `ExecuteSqlRaw()` on EF contexts and `ExecuteReader()`/`ExecuteNonQuery()`/`ExecuteScalar()`/`Open()` on ADO connections block a pool thread for the round trip. Use `...Async(cancellationToken)`. Do not flag sync calls in: migrations/seeding at startup, CLI tools, design-time factories, tests, or code that runs on a dedicated thread.
- Pass the token to every async EF call; keep the context scoped to the request; one concurrent operation per context (see `task-coordination.md`).
- Materialization: `ToListAsync` then in-memory `Count/Any/Where` (`async-enumeration.md`); `AsNoTracking()` for read-only; paginate large reads.
- `FindAsync(key)` consults the change tracker first: not a candidate for "parallelize" on a shared context.
- Do not store a `DbContext` in a singleton; for background work use `IDbContextFactory<T>` or a new scope.
- `SaveChangesAsync` after cancellation: the transaction may already have committed server-side; non-idempotent operations need idempotency keys or a non-cancellable token (and a documented reason).
- Connection exhaustion: awaiting slow external calls **while holding** an open transaction/connection (explicit `BeginTransaction` around HTTP calls) pins pool connections - move the external call outside the transaction scope.

## Azure SDK, Blob Storage, Redis, file system
- Azure SDK (`Azure.*` v12 clients): every operation has `Async` variants with `CancellationToken`; sync variants (`Download`, `Upload`, `GetProperties`) on request paths are `IO001`. Clients are thread-safe singletons - do not create per call.
- Blob streaming: prefer `OpenReadAsync`/`DownloadToAsync(stream, ct)` over `DownloadContent()` for large blobs; dispose streams with `await using`.
- StackExchange.Redis: all `*Async` methods exist; the sync methods block (and the library warns against sync-over-async); no `CancellationToken` parameters - to bound waiting use `task.WaitAsync(ct)` and state that the command still completes. Single `ConnectionMultiplexer` per app; awaiting `ConnectAsync` in constructors is another `Constructors` case.
- File system: `File.ReadAllTextAsync`/`ReadAllBytesAsync`/`WriteAllTextAsync`/`StreamReader.ReadToEndAsync`; large files via `FileStream(..., FileOptions.Asynchronous)` and `CopyToAsync`. Plain sync file I/O is acceptable in CLI/startup contexts. Note: on Linux file async I/O is largely thread-pool based; the benefit is mainly not blocking the caller - recommend only on contended request paths.
- **Do not recommend async where the operation is CPU-bound or no async API exists** (hashing, compression of in-memory buffers, `Regex`, JSON of small objects, `Path` operations). Offloading CPU work is a separate question (`blocking-and-thread-pool-starvation.md`).

## Severity guidance
| Finding | Typical |
|---|---|
| Sync DB/HTTP/file call on a hot request path with concurrency | High (starvation) |
| Same, on a low-traffic admin endpoint | Low/Medium |
| Sync call at startup/migration/CLI | Informational/not reported |
| `new HttpClient()` per request | Medium (High under load: socket exhaustion) |
| Missing token on EF/HTTP call in request path | Medium |
| Whole large body buffered in memory | Medium (High if untrusted size - DoS) |

## References
- ASP.NET Core best practices: <https://learn.microsoft.com/aspnet/core/fundamentals/best-practices>
- `IHttpClientFactory`: <https://learn.microsoft.com/dotnet/core/extensions/httpclient-factory>
- HttpClient guidelines: <https://learn.microsoft.com/dotnet/fundamentals/networking/http/httpclient-guidelines>
- EF Core async: <https://learn.microsoft.com/ef/core/miscellaneous/async>
- `DbContext` lifetime/threading: <https://learn.microsoft.com/ef/core/dbcontext-configuration/>
- Azure SDK for .NET guidelines: <https://learn.microsoft.com/dotnet/azure/sdk/azure-sdk-for-dotnet>
- StackExchange.Redis async basics: <https://github.com/StackExchange/StackExchange.Redis/blob/main/docs/Basics.md>
- Kestrel options (`AllowSynchronousIO`): <https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/options>

## Large request bodies (scanner `IO006`)

`new StreamReader(Request.Body)` followed by `ReadToEnd`/`ReadToEndAsync`, or `Request.Body.CopyTo(Async)` into a `MemoryStream`, buffers the whole body (large-object-heap pressure, memory exhaustion under concurrent uploads). Recommend streaming (`JsonSerializer.DeserializeAsync` on the body stream, `IAsyncEnumerable<T>` responses) and a request size limit. Severity depends on a known size bound: an unbounded endpoint is Medium; a size-limited one is Informational. Sources: `SRC/AspNetCoreGuidance.md` "Avoid reading large request bodies or response bodies into memory"; `Scenarios/BigJsonInputController`.
