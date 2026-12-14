using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;

namespace AsyncAwaitAuditor.Roslyn;

public static class CallChainTracer
{
    public const int MaxDepthLimit = 6;
    public const int MaxNodes = 200;

    private static readonly string[] BlockingMembers = [nameof(Task<int>.Result), nameof(Task.Wait), nameof(Task.GetAwaiter), "GetResult"];

    public static async Task<CallChain> TraceAsync(WorkspaceSession session, IMethodSymbol root, CallDirection direction, int maxDepth, CancellationToken cancellationToken)
    {
        if (maxDepth is < 1 or > MaxDepthLimit)
        {
            throw new AuditException(ErrorCode.InvalidArgument, $"maxDepth must be between 1 and {MaxDepthLimit}.");
        }

        var project = session.Solution.GetProject(root.ContainingAssembly) ?? throw new AuditException(ErrorCode.NoSource, $"{root.Name} is not declared in the loaded solution.");
        var state = new TraceState(session, new AsyncTypes((await project.GetCompilationAsync(cancellationToken))!));
        state.Add(root, external: false);
        if (direction is CallDirection.Callers or CallDirection.Both)
        {
            await WalkAsync(state, root, maxDepth, callers: true, cancellationToken);
        }

        if (direction is CallDirection.Callees or CallDirection.Both)
        {
            await WalkAsync(state, root, maxDepth, callers: false, cancellationToken);
        }

        return new CallChain(Describe(root, state.Types, session.SolutionDirectory), direction, state.Nodes.Values.ToList(), state.Edges, state.Truncated, session.WorkspaceWarning());
    }

    private static async Task WalkAsync(TraceState state, IMethodSymbol start, int maxDepth, bool callers, CancellationToken cancellationToken)
    {
        var frontier = new List<IMethodSymbol> { start };
        for (var depth = 0; depth < maxDepth && frontier.Count > 0; depth++)
        {
            var next = new List<IMethodSymbol>();
            foreach (var method in frontier)
            {
                var edges = callers ? await CallersOfAsync(state, method, cancellationToken) : await CalleesOfAsync(state, method, cancellationToken);
                foreach (var (other, edge, external) in edges)
                {
                    if (state.Nodes.Count >= MaxNodes && !state.Nodes.ContainsKey(SymbolResolver.Describe(other)))
                    {
                        state.Truncated = true;
                        continue;
                    }

                    state.Edges.Add(edge);
                    if (state.Add(other, external) && !external)
                    {
                        next.Add(other);
                    }
                }
            }

            frontier = next;
        }

        state.Truncated |= frontier.Count > 0;
    }

    private static async Task<IEnumerable<(IMethodSymbol, ChainEdge, bool)>> CallersOfAsync(TraceState state, IMethodSymbol method, CancellationToken cancellationToken)
    {
        var results = new List<(IMethodSymbol, ChainEdge, bool)>();
        foreach (var caller in await SymbolFinder.FindCallersAsync(method, state.Session.Solution, cancellationToken))
        {
            if (caller.CallingSymbol is not IMethodSymbol callingMethod)
            {
                continue;
            }

            foreach (var location in caller.Locations.Where(location => location.IsInSource))
            {
                var edge = await EdgeAsync(state, callingMethod, method, location.SourceTree!, location.SourceSpan, cancellationToken);
                if (edge is not null)
                {
                    results.Add((callingMethod, edge, false));
                }
            }
        }

        return results;
    }

    private static async Task<IEnumerable<(IMethodSymbol, ChainEdge, bool)>> CalleesOfAsync(TraceState state, IMethodSymbol method, CancellationToken cancellationToken)
    {
        var results = new List<(IMethodSymbol, ChainEdge, bool)>();
        foreach (var syntax in method.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(cancellationToken)).OfType<MethodDeclarationSyntax>().Take(1))
        {
            var model = await state.ModelAsync(syntax.SyntaxTree, cancellationToken);
            foreach (var call in syntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (model.GetSymbolInfo(call, cancellationToken).Symbol is not IMethodSymbol callee)
                {
                    continue;
                }

                var inSource = callee.Locations.Any(location => location.IsInSource);
                if (!inSource && !state.Types.IsTaskLike(callee.ReturnType))
                {
                    continue;
                }

                results.Add((callee.OriginalDefinition, Edge(state, method, callee.OriginalDefinition, call, model), !inSource));
            }
        }

        return results;
    }

    private static async Task<ChainEdge?> EdgeAsync(TraceState state, IMethodSymbol from, IMethodSymbol to, SyntaxTree tree, Microsoft.CodeAnalysis.Text.TextSpan span, CancellationToken cancellationToken)
    {
        var call = (await tree.GetRootAsync(cancellationToken)).FindNode(span).AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
        return call is null ? null : Edge(state, from, to, call, await state.ModelAsync(tree, cancellationToken));
    }

    private static ChainEdge Edge(TraceState state, IMethodSymbol from, IMethodSymbol to, InvocationExpressionSyntax call, SemanticModel model)
    {
        var lineSpan = call.SyntaxTree.GetLineSpan(call.Span);
        var path = Path.GetRelativePath(state.Session.SolutionDirectory, call.SyntaxTree.FilePath).Replace('\\', '/');
        var site = new SourceLocation(path, lineSpan.StartLinePosition.Line + 1, lineSpan.StartLinePosition.Character + 1, lineSpan.EndLinePosition.Line + 1, lineSpan.EndLinePosition.Character + 1);
        return new ChainEdge(SymbolResolver.Describe(from), SymbolResolver.Describe(to), site, Classify(call), PassesToken(call, model, state.Types));
    }

    public static CallStyle Classify(InvocationExpressionSyntax call)
    {
        SyntaxNode node = call;
        if (node.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait" } access && access.Parent is InvocationExpressionSyntax configured)
        {
            node = configured;
        }

        return node.Parent switch
        {
            AwaitExpressionSyntax => CallStyle.Awaited,
            MemberAccessExpressionSyntax member when BlockingMembers.Contains(member.Name.Identifier.ValueText) => CallStyle.Blocking,
            ExpressionStatementSyntax => CallStyle.Discarded,
            ReturnStatementSyntax or ArrowExpressionClauseSyntax => CallStyle.Returned,
            _ => CallStyle.Other,
        };
    }

    public static bool PassesToken(InvocationExpressionSyntax call, SemanticModel model, AsyncTypes types) =>
        call.ArgumentList.Arguments.Any(argument => AsyncTypes.Is(types.CancellationToken, model.GetTypeInfo(argument.Expression).Type));

    public static MethodRef Describe(IMethodSymbol method, AsyncTypes types, string rootDirectory)
    {
        var location = method.Locations.FirstOrDefault(candidate => candidate.IsInSource);
        return new MethodRef(
            SymbolResolver.Describe(method),
            method.Name,
            method.ContainingType.ToDisplayString(),
            location is null ? null : Relative(location, rootDirectory),
            method.IsAsync,
            method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
            method.Parameters.Any(parameter => AsyncTypes.Is(types.CancellationToken, parameter.Type)));
    }

    private static SourceLocation Relative(Location location, string rootDirectory)
    {
        var span = location.GetLineSpan();
        return new SourceLocation(Path.GetRelativePath(rootDirectory, span.Path).Replace('\\', '/'), span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1, span.EndLinePosition.Line + 1, span.EndLinePosition.Character + 1);
    }

    private sealed class TraceState(WorkspaceSession session, AsyncTypes types)
    {
        private readonly Dictionary<SyntaxTree, SemanticModel> models = [];

        public WorkspaceSession Session { get; } = session;

        public Dictionary<string, ChainNode> Nodes { get; } = [];

        public List<ChainEdge> Edges { get; } = [];

        public bool Truncated { get; set; }

        public AsyncTypes Types { get; } = types;

        public bool Add(IMethodSymbol method, bool external)
        {
            var id = SymbolResolver.Describe(method);
            if (Nodes.ContainsKey(id))
            {
                return false;
            }

            Nodes[id] = new ChainNode(Describe(method, Types, Session.SolutionDirectory), external);
            return true;
        }

        public async Task<SemanticModel> ModelAsync(SyntaxTree tree, CancellationToken cancellationToken)
        {
            if (!models.TryGetValue(tree, out var model))
            {
                var document = Session.Solution.GetDocument(tree)!;
                model = (await document.GetSemanticModelAsync(cancellationToken))!;
                models[tree] = model;
            }

            return model;
        }
    }
}
