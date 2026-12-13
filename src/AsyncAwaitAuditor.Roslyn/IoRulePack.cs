using AsyncAwaitAuditor.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AsyncAwaitAuditor.Roslyn;

public sealed class IoRulePack : IRulePack
{
    private const int MaxOriginDepth = 8;

    private static readonly string[] SyncReadMethods =
    [
        nameof(Stream.Read),
        nameof(Stream.ReadByte),
        nameof(Stream.CopyTo),
        nameof(TextReader.ReadToEnd),
        nameof(TextReader.ReadLine),
        nameof(TextReader.ReadBlock),
    ];

    private const string DeserializeMethod = "Deserialize";
    private const string BodyProperty = "Body";
    private const string ContentProperty = "Content";

    public AuditProfile Profile => AuditProfile.Io;

    private enum StreamOrigin
    {
        None,
        RequestBody,
        ResponseStream,
    }

    public IEnumerable<Finding> Analyze(TreeContext context)
    {
        foreach (var node in context.Root.DescendantNodes())
        {
            var finding = node switch
            {
                BaseObjectCreationExpressionSyntax creation => PerCallHttpClient(context, creation),
                InvocationExpressionSyntax invocation => SyncStreamRead(context, invocation),
                _ => null,
            };
            if (finding is not null)
            {
                yield return finding;
            }
        }
    }

    private static Finding? PerCallHttpClient(TreeContext context, BaseObjectCreationExpressionSyntax creation)
    {
        if (!AsyncTypes.Is(context.Types.HttpClient, context.Model.GetTypeInfo(creation).Type)
            || creation.Parent is not EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: LocalDeclarationStatementSyntax or UsingStatementSyntax } } }
            || creation.Ancestors().Any(ancestor => ancestor is ConstructorDeclarationSyntax or GlobalStatementSyntax)
            || UsesSharedHandler(context, creation))
        {
            return null;
        }

        return context.Report(RuleCatalog.HttpClientMisuse, creation, "A new HttpClient per call exhausts sockets (even when disposed) and ignores DNS changes.");
    }

    private static bool UsesSharedHandler(TreeContext context, BaseObjectCreationExpressionSyntax creation) =>
        creation.ArgumentList?.Arguments.Any(argument =>
            argument.Expression is not BaseObjectCreationExpressionSyntax
            && AsyncTypes.DerivesFrom(context.Model.GetTypeInfo(argument.Expression).Type, context.Types.HttpMessageHandler)) == true;

    private static Finding? SyncStreamRead(TreeContext context, InvocationExpressionSyntax invocation)
    {
        if (context.Model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
        {
            return null;
        }

        var origin = method switch
        {
            { Name: DeserializeMethod } when AsyncTypes.IsAny(context.Types.JsonSerializers, method.ContainingType) =>
                invocation.ArgumentList.Arguments.Select(argument => OriginOf(context, argument.Expression, 0)).FirstOrDefault(found => found != StreamOrigin.None),
            _ when SyncReadMethods.Contains(method.Name) && IsStreamOrReader(context.Types, method.ContainingType) && invocation.Expression is MemberAccessExpressionSyntax access =>
                OriginOf(context, access.Expression, 0),
            _ => StreamOrigin.None,
        };

        return origin switch
        {
            StreamOrigin.RequestBody => context.Report(RuleCatalog.SyncBodyAccess, invocation, $"{method.Name} reads the HTTP request body synchronously; Kestrel disallows synchronous reads by default and they block a thread on slow clients."),
            StreamOrigin.ResponseStream => context.Report(RuleCatalog.SyncIo, invocation, $"{method.Name} reads an unbuffered HTTP response stream synchronously, blocking a thread-pool thread on a slow back end."),
            _ => null,
        };
    }

    private static bool IsStreamOrReader(AsyncTypes types, INamedTypeSymbol type) =>
        AsyncTypes.DerivesFrom(type, types.Stream) || AsyncTypes.DerivesFrom(type, types.TextReader);

    // ponytail: follows single-assignment locals and wrapper constructors only; reassigned locals can mislead.
    private static StreamOrigin OriginOf(TreeContext context, ExpressionSyntax expression, int depth)
    {
        if (depth > MaxOriginDepth)
        {
            return StreamOrigin.None;
        }

        return expression switch
        {
            AwaitExpressionSyntax await => OriginOf(context, await.Expression, depth + 1),
            ParenthesizedExpressionSyntax parenthesized => OriginOf(context, parenthesized.Expression, depth + 1),
            MemberAccessExpressionSyntax access when IsRequestBody(context, access) => StreamOrigin.RequestBody,
            IdentifierNameSyntax name => OriginOfLocal(context, name, depth),
            BaseObjectCreationExpressionSyntax creation => (creation.ArgumentList?.Arguments ?? []).Select(argument => OriginOf(context, argument.Expression, depth + 1)).FirstOrDefault(found => found != StreamOrigin.None),
            InvocationExpressionSyntax invocation => OriginOfInvocation(context, invocation, depth),
            _ => StreamOrigin.None,
        };
    }

    private static bool IsRequestBody(TreeContext context, MemberAccessExpressionSyntax access) =>
        access.Name.Identifier.ValueText == BodyProperty
        && context.Model.GetSymbolInfo(access).Symbol is IPropertySymbol { ContainingType: { } owner }
        && AsyncTypes.Is(context.Types.HttpRequest, owner);

    private static StreamOrigin OriginOfLocal(TreeContext context, IdentifierNameSyntax name, int depth) =>
        InitializerOf(context, name) is { } initializer ? OriginOf(context, initializer, depth + 1) : StreamOrigin.None;

    private static ExpressionSyntax? InitializerOf(TreeContext context, ExpressionSyntax expression) =>
        context.Model.GetSymbolInfo(expression).Symbol is ILocalSymbol local
        && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: var value }
            ? value
            : null;

    private static StreamOrigin OriginOfInvocation(TreeContext context, InvocationExpressionSyntax invocation, int depth)
    {
        if (context.Model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
        {
            return StreamOrigin.None;
        }

        return method.Name switch
        {
            nameof(HttpClient.GetStreamAsync) when AsyncTypes.Is(context.Types.HttpClient, method.ContainingType) => StreamOrigin.ResponseStream,
            nameof(HttpContent.ReadAsStreamAsync) when AsyncTypes.Is(context.Types.HttpContent, method.ContainingType) && ResponseReadWithoutBuffering(context, invocation) => StreamOrigin.ResponseStream,
            _ => StreamOrigin.None,
        };
    }

    private static bool ResponseReadWithoutBuffering(TreeContext context, InvocationExpressionSyntax invocation) =>
        invocation.Expression is MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: ContentProperty } content }
        && InitializerOf(context, content.Expression) is { } response
        && response.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(call =>
            call.ArgumentList.Arguments.Any(argument => IsResponseHeadersRead(context, argument.Expression)));

    private static bool IsResponseHeadersRead(TreeContext context, ExpressionSyntax expression) =>
        AsyncTypes.Is(context.Types.HttpCompletionOption, context.Model.GetTypeInfo(expression).Type)
        && context.Model.GetConstantValue(expression) is { HasValue: true, Value: { } value }
        && Convert.ToInt32(value) == (int)HttpCompletionOption.ResponseHeadersRead;
}
