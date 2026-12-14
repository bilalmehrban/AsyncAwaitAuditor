using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace AsyncAwaitAuditor.Roslyn;

public sealed class AsyncTypes
{
    private const string HttpRequestMetadataName = "Microsoft.AspNetCore.Http.HttpRequest";
    private const string ControllerBaseMetadataName = "Microsoft.AspNetCore.Mvc.ControllerBase";
    private const string HttpContextMetadataName = "Microsoft.AspNetCore.Http.HttpContext";
    private const string HttpResponseMetadataName = "Microsoft.AspNetCore.Http.HttpResponse";
    private const string HttpContextAccessorMetadataName = "Microsoft.AspNetCore.Http.IHttpContextAccessor";
    private const string DbContextMetadataName = "Microsoft.EntityFrameworkCore.DbContext";
    private const string NewtonsoftSerializerMetadataName = "Newtonsoft.Json.JsonSerializer";
    private const string NewtonsoftJsonReaderMetadataName = "Newtonsoft.Json.JsonReader";

    private static readonly string[] TestAssemblyPrefixes = ["xunit", "nunit.framework", "Microsoft.VisualStudio.TestPlatform.TestFramework"];

    public AsyncTypes(Compilation compilation)
    {
        INamedTypeSymbol? Resolve(string metadataName) => compilation.GetTypeByMetadataName(metadataName);
        INamedTypeSymbol? ResolveType(Type type) => Resolve(type.FullName!);

        Task = ResolveType(typeof(Task));
        TaskFactory = ResolveType(typeof(TaskFactory));
        TaskTypes = [Task, ResolveType(typeof(Task<>)), ResolveType(typeof(ValueTask)), ResolveType(typeof(ValueTask<>))];
        AwaiterTypes =
        [
            ResolveType(typeof(TaskAwaiter)),
            ResolveType(typeof(TaskAwaiter<>)),
            ResolveType(typeof(ValueTaskAwaiter)),
            ResolveType(typeof(ValueTaskAwaiter<>)),
            ResolveType(typeof(ConfiguredTaskAwaitable.ConfiguredTaskAwaiter)),
            ResolveType(typeof(ConfiguredTaskAwaitable<>.ConfiguredTaskAwaiter)),
            ResolveType(typeof(ConfiguredValueTaskAwaitable.ConfiguredValueTaskAwaiter)),
            ResolveType(typeof(ConfiguredValueTaskAwaitable<>.ConfiguredValueTaskAwaiter)),
        ];
        CancellationToken = ResolveType(typeof(CancellationToken));
        CancellationTokenSource = ResolveType(typeof(CancellationTokenSource));
        TaskCompletionSources = [ResolveType(typeof(TaskCompletionSource)), ResolveType(typeof(TaskCompletionSource<>))];
        TaskCreationOptions = ResolveType(typeof(TaskCreationOptions));
        ControllerBase = Resolve(ControllerBaseMetadataName);
        SemaphoreSlim = ResolveType(typeof(SemaphoreSlim));
        ThreadPool = ResolveType(typeof(ThreadPool));
        RequestScopedTypes = [Resolve(HttpContextMetadataName), Resolve(HttpRequestMetadataName), Resolve(HttpResponseMetadataName)];
        DbContext = Resolve(DbContextMetadataName);
        HttpContextAccessor = Resolve(HttpContextAccessorMetadataName);
        Disposables = [ResolveType(typeof(IDisposable)), ResolveType(typeof(IAsyncDisposable))];
        HttpResponseMessage = ResolveType(typeof(HttpResponseMessage));
        CancellationTokenRegistration = ResolveType(typeof(CancellationTokenRegistration));
        DisposalIsNoOp =
        [
            ResolveType(typeof(MemoryStream)),
            ResolveType(typeof(StringReader)),
            ResolveType(typeof(StringWriter)),
            ResolveType(typeof(CancellationTokenSource)),
            ResolveType(typeof(HttpClient)),
            ResolveType(typeof(SemaphoreSlim)),
            ..TaskTypes,
        ];
        Thread = ResolveType(typeof(Thread));
        Monitor = ResolveType(typeof(Monitor));
        Mutex = ResolveType(typeof(Mutex));
        WaitHandle = ResolveType(typeof(WaitHandle));
        BlockingCollection = ResolveType(typeof(BlockingCollection<>));
        TrivialWorkTypes = [ResolveType(typeof(object)), ResolveType(typeof(string)), ResolveType(typeof(Guid)), ResolveType(typeof(DateTime)), ResolveType(typeof(DateTimeOffset)), ResolveType(typeof(TimeSpan)), ResolveType(typeof(Math)), ResolveType(typeof(Array))];
        EventArgs = ResolveType(typeof(EventArgs));
        HttpClient = ResolveType(typeof(HttpClient));
        HttpMessageHandler = ResolveType(typeof(HttpMessageHandler));
        HttpCompletionOption = ResolveType(typeof(HttpCompletionOption));
        HttpContent = ResolveType(typeof(HttpContent));
        Stream = ResolveType(typeof(Stream));
        TextReader = ResolveType(typeof(TextReader));
        HttpRequest = Resolve(HttpRequestMetadataName);
        JsonSerializers = [ResolveType(typeof(JsonSerializer)), Resolve(NewtonsoftSerializerMetadataName)];
        NewtonsoftJsonReader = Resolve(NewtonsoftJsonReaderMetadataName);
        IsTestCode = compilation.ReferencedAssemblyNames.Any(name => TestAssemblyPrefixes.Any(prefix => name.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
    }

    public INamedTypeSymbol? Task { get; }

    public INamedTypeSymbol? TaskFactory { get; }

    public INamedTypeSymbol?[] TaskTypes { get; }

    public INamedTypeSymbol?[] AwaiterTypes { get; }

    public INamedTypeSymbol? CancellationToken { get; }

    public INamedTypeSymbol? CancellationTokenSource { get; }

    public INamedTypeSymbol?[] TaskCompletionSources { get; }

    public INamedTypeSymbol? TaskCreationOptions { get; }

    public INamedTypeSymbol? ControllerBase { get; }

    public INamedTypeSymbol? SemaphoreSlim { get; }

    public INamedTypeSymbol? ThreadPool { get; }

    public INamedTypeSymbol?[] RequestScopedTypes { get; }

    public INamedTypeSymbol? DbContext { get; }

    public INamedTypeSymbol? HttpContextAccessor { get; }

    public INamedTypeSymbol?[] Disposables { get; }

    public INamedTypeSymbol? HttpResponseMessage { get; }

    public INamedTypeSymbol? CancellationTokenRegistration { get; }

    // Types whose Dispose is a no-op, owned elsewhere (CTS has ASYNC026, HttpClient has ASYNC036) or conventionally left to the GC.
    public INamedTypeSymbol?[] DisposalIsNoOp { get; }

    public INamedTypeSymbol? Thread { get; }

    public INamedTypeSymbol? Monitor { get; }

    public INamedTypeSymbol? Mutex { get; }

    public INamedTypeSymbol? WaitHandle { get; }

    public INamedTypeSymbol? BlockingCollection { get; }

    // BCL types whose members are cheap and side-effect free enough that a thread-pool hop dwarfs them.
    public INamedTypeSymbol?[] TrivialWorkTypes { get; }

    public INamedTypeSymbol? EventArgs { get; }

    public INamedTypeSymbol? HttpClient { get; }

    public INamedTypeSymbol? HttpMessageHandler { get; }

    public INamedTypeSymbol? HttpCompletionOption { get; }

    public INamedTypeSymbol? HttpContent { get; }

    public INamedTypeSymbol? Stream { get; }

    public INamedTypeSymbol? TextReader { get; }

    public INamedTypeSymbol? HttpRequest { get; }

    public INamedTypeSymbol?[] JsonSerializers { get; }

    public INamedTypeSymbol? NewtonsoftJsonReader { get; }

    public bool IsTestCode { get; }

    public bool IsTaskLike(ITypeSymbol? type) => type is INamedTypeSymbol named && IsAny(TaskTypes, named);

    public static bool IsAny(INamedTypeSymbol?[] candidates, ITypeSymbol? type) =>
        type is not null && candidates.Any(candidate => SymbolEqualityComparer.Default.Equals(candidate, type.OriginalDefinition));

    public static bool Is(INamedTypeSymbol? expected, ITypeSymbol? actual) =>
        expected is not null && actual is not null && SymbolEqualityComparer.Default.Equals(expected, actual.OriginalDefinition);

    public static bool DerivesFrom(ITypeSymbol? type, INamedTypeSymbol? baseType)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (Is(baseType, current))
            {
                return true;
            }
        }

        return false;
    }
}
