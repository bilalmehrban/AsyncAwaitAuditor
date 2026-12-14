using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Core;
using AsyncAwaitAuditor.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace AsyncAwaitAuditor.Rules;

// Reporting lives with the rules so the semantic layer (Roslyn) stays free of the rule catalogue.
public static class TreeContextReporting
{
    private const int MaxSnippetLength = 500;

    public static Finding Report(this TreeContext context, RuleInfo rule, SyntaxNode node, string reason, Confidence? confidence = null, Severity? severity = null) =>
        context.Report(rule, node.Span, reason, confidence, severity);

    public static Finding Report(this TreeContext context, RuleInfo rule, TextSpan span, string reason, Confidence? confidence = null, Severity? severity = null)
    {
        var location = context.Locate(span);
        return new Finding(
            FindingId: $"{rule.Id}:{location.Path}:{location.StartLine}:{location.StartColumn}",
            RuleId: rule.Id,
            Title: rule.Title,
            Severity: context.Types.IsTestCode ? Severity.Informational : severity ?? rule.Severity,
            Location: location,
            Evidence: new Evidence(Snippet(context, span), reason),
            Recommendation: new Recommendation(rule.Recommendation),
            Confidence: confidence is Contracts.Confidence.High ? null : confidence,
            SourceKind: context.Types.IsTestCode ? SourceKind.Test : null);
    }

    private static string Snippet(TreeContext context, TextSpan span)
    {
        var text = context.Tree.GetText().ToString(span);
        var firstLineEnd = text.IndexOfAny(['\r', '\n']);
        var snippet = firstLineEnd < 0 ? text : text[..firstLineEnd] + " …";
        return snippet.Length <= MaxSnippetLength ? snippet : snippet[..MaxSnippetLength];
    }
}
