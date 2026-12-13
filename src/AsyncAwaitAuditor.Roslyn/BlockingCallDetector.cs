using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AsyncAwaitAuditor.Roslyn;

public sealed class BlockingCallDetector
{
    private const int MaxSnippetLength = 500;
    private const string AwaiterNamespace = "System.Runtime.CompilerServices.";

    private static readonly string[] CandidateNames =
    [
        nameof(Task<int>.Result),
        nameof(Task.Wait),
        nameof(Task.WaitAll),
        nameof(Task.WaitAny),
        nameof(System.Runtime.CompilerServices.TaskAwaiter.GetResult),
    ];

    private static readonly string[] GeneratedFileSuffixes = [".g.cs", ".generated.cs", ".designer.cs"];

    private static readonly string[] TestAssemblyPrefixes = ["xunit", "nunit.framework", "Microsoft.VisualStudio.TestPlatform.TestFramework"];

    private static readonly Dictionary<string, BlockingRule> Rules = new()
    {
        [RuleIds.BlockingResult] = new(RuleIds.BlockingResult, "Blocking task result", ".Result blocks the calling thread until the task completes.", "Make the caller async and await the task."),
        [RuleIds.BlockingWait] = new(RuleIds.BlockingWait, "Blocking task wait", "Wait/WaitAll/WaitAny block the calling thread until the task(s) complete.", "Make the caller async and await the task (Task.WhenAll/WhenAny for several)."),
        [RuleIds.SyncOverAsyncUnwrap] = new(RuleIds.SyncOverAsyncUnwrap, "Sync-over-async unwrap", "GetAwaiter().GetResult() blocks the calling thread until the task completes.", "Make the caller async and await the task."),
    };

    private readonly INamedTypeSymbol?[] taskTypes;
    private readonly INamedTypeSymbol?[] awaiterTypes;
    private readonly bool isTestCode;

    public BlockingCallDetector(Compilation compilation)
    {
        taskTypes = Resolve(compilation, "System.Threading.Tasks.Task", "System.Threading.Tasks.Task`1", "System.Threading.Tasks.ValueTask", "System.Threading.Tasks.ValueTask`1");
        awaiterTypes = Resolve(
            compilation,
            AwaiterNamespace + "TaskAwaiter",
            AwaiterNamespace + "TaskAwaiter`1",
            AwaiterNamespace + "ValueTaskAwaiter",
            AwaiterNamespace + "ValueTaskAwaiter`1",
            AwaiterNamespace + "ConfiguredTaskAwaitable+ConfiguredTaskAwaiter",
            AwaiterNamespace + "ConfiguredTaskAwaitable`1+ConfiguredTaskAwaiter",
            AwaiterNamespace + "ConfiguredValueTaskAwaitable+ConfiguredValueTaskAwaiter",
            AwaiterNamespace + "ConfiguredValueTaskAwaitable`1+ConfiguredValueTaskAwaiter");
        isTestCode = compilation.ReferencedAssemblyNames.Any(name => TestAssemblyPrefixes.Any(prefix => name.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
    }

    public async Task<IReadOnlyList<Finding>> DetectAsync(Compilation compilation, string rootDirectory, bool includeTestCode, CancellationToken cancellationToken)
    {
        if (isTestCode && !includeTestCode)
        {
            return [];
        }

        var findings = new List<Finding>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = await tree.GetRootAsync(cancellationToken);
            if (IsGenerated(tree, root))
            {
                continue;
            }

            var model = compilation.GetSemanticModel(tree);
            foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(name => CandidateNames.Contains(name.Identifier.ValueText)))
            {
                if (Classify(model.GetSymbolInfo(name, cancellationToken).Symbol) is { } rule && !IsCompletedBefore(model, name, rule, cancellationToken))
                {
                    findings.Add(ToFinding(rule, name, tree, rootDirectory));
                }
            }
        }

        return findings;
    }

    private BlockingRule? Classify(ISymbol? symbol) => symbol switch
    {
        IPropertySymbol { Name: nameof(Task<int>.Result) } property when IsAny(taskTypes, property.ContainingType) => Rules[RuleIds.BlockingResult],
        IMethodSymbol { Name: nameof(Task.Wait) or nameof(Task.WaitAll) or nameof(Task.WaitAny) } method when IsAny(taskTypes, method.ContainingType) => Rules[RuleIds.BlockingWait],
        IMethodSymbol { Name: nameof(System.Runtime.CompilerServices.TaskAwaiter.GetResult) } method when IsAny(awaiterTypes, method.ContainingType) => Rules[RuleIds.SyncOverAsyncUnwrap],
        _ => null,
    };

    private static bool IsAny(INamedTypeSymbol?[] candidates, INamedTypeSymbol type) =>
        candidates.Any(candidate => SymbolEqualityComparer.Default.Equals(candidate, type.OriginalDefinition));

    private static INamedTypeSymbol?[] Resolve(Compilation compilation, params string[] metadataNames) =>
        metadataNames.Select(compilation.GetTypeByMetadataName).ToArray();

    // ponytail: only straight-line awaits in an enclosing block are recognised; add flow analysis if false positives matter.
    private bool IsCompletedBefore(SemanticModel model, IdentifierNameSyntax name, BlockingRule rule, CancellationToken cancellationToken)
    {
        if (rule.Id != RuleIds.BlockingResult || name.Parent is not MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver })
        {
            return false;
        }

        var receiverSymbol = model.GetSymbolInfo(receiver, cancellationToken).Symbol;
        if (receiverSymbol is not (ILocalSymbol or IParameterSymbol))
        {
            return false;
        }

        var body = name.Ancestors().FirstOrDefault(node => node is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax);
        return body is not null && body.DescendantNodes().OfType<AwaitExpressionSyntax>().Any(await =>
            await.Span.End <= name.SpanStart
            && DominatesUse(await, name)
            && AwaitCompletes(model, await.Expression, receiverSymbol, cancellationToken));
    }

    private static bool DominatesUse(AwaitExpressionSyntax await, SyntaxNode use) =>
        await.Ancestors().OfType<StatementSyntax>().FirstOrDefault()?.Parent is BlockSyntax block && block.Span.Contains(use.Span);

    private bool AwaitCompletes(SemanticModel model, ExpressionSyntax operand, ISymbol? receiver, CancellationToken cancellationToken)
    {
        operand = Unwrap(operand);
        if (SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(operand, cancellationToken).Symbol, receiver))
        {
            return true;
        }

        return operand is InvocationExpressionSyntax invocation
            && model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol { Name: nameof(Task.WhenAll) } method
            && IsAny(taskTypes, method.ContainingType)
            && invocation.ArgumentList.Arguments
                .SelectMany(WhenAllOperands)
                .Any(expression => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(expression, cancellationToken).Symbol, receiver));
    }

    private static IEnumerable<SyntaxNode> WhenAllOperands(ArgumentSyntax argument) =>
        argument.Expression is ImplicitArrayCreationExpressionSyntax or ArrayCreationExpressionSyntax or CollectionExpressionSyntax
            ? argument.Expression.DescendantNodes().OfType<IdentifierNameSyntax>()
            : [argument.Expression];

    private static ExpressionSyntax Unwrap(ExpressionSyntax operand) =>
        operand is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: nameof(Task.ConfigureAwait) } configure }
            ? configure.Expression
            : operand;

    private static bool IsGenerated(SyntaxTree tree, SyntaxNode root) =>
        GeneratedFileSuffixes.Any(suffix => tree.FilePath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        || root.GetLeadingTrivia().ToString().Contains("<auto-generated", StringComparison.OrdinalIgnoreCase);

    private Finding ToFinding(BlockingRule rule, IdentifierNameSyntax name, SyntaxTree tree, string rootDirectory)
    {
        var expression = ExpressionOf(name);
        var span = tree.GetLineSpan(expression.Span);
        var path = Path.IsPathRooted(tree.FilePath) ? Path.GetRelativePath(rootDirectory, tree.FilePath).Replace('\\', '/') : tree.FilePath;
        var (startLine, startColumn) = (span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1);
        var snippet = expression.ToString();
        return new Finding(
            FindingId: $"{rule.Id}:{path}:{startLine}:{startColumn}",
            RuleId: rule.Id,
            Title: rule.Title,
            Severity: isTestCode ? Severity.Informational : Severity.High,
            Location: new SourceLocation(path, startLine, startColumn, span.EndLinePosition.Line + 1, span.EndLinePosition.Character + 1),
            Evidence: new Evidence(snippet.Length <= MaxSnippetLength ? snippet : snippet[..MaxSnippetLength], rule.Reason),
            Recommendation: new Recommendation(rule.Recommendation),
            SourceKind: isTestCode ? SourceKind.Test : null);
    }

    private static ExpressionSyntax ExpressionOf(IdentifierNameSyntax name) => name.Parent switch
    {
        MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax invocation } access when access.Name == name => invocation,
        MemberAccessExpressionSyntax access when access.Name == name => access,
        _ => name,
    };

    private sealed record BlockingRule(string Id, string Title, string Reason, string Recommendation);
}
