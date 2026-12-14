using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Core;

namespace AsyncAwaitAuditor.Tests.Unit;

public class FindingQueriesTests
{
    private static Finding Make(string rule, string path, int line, Severity severity = Severity.High) => new(
        $"{rule}:{path}:{line}:1", rule, "t", severity, new SourceLocation(path, line, 1, line, 5), new Evidence("s", "r"), new Recommendation("fix"));

    [Fact]
    public void Normalize_MergesDuplicateIdsAndSortsByPathLineRule()
    {
        var sorted = FindingQueries.Normalize([Make("B", "z.cs", 1), Make("A", "a.cs", 9), Make("A", "a.cs", 2), Make("A", "a.cs", 2)]);

        Assert.Equal(["a.cs:2", "a.cs:9", "z.cs:1"], sorted.Select(finding => $"{finding.Location.Path}:{finding.Location.StartLine}"));
    }

    [Fact]
    public void Page_FiltersByRuleSeverityAndPath_AndReportsTruncation()
    {
        var findings = FindingQueries.Normalize([Make("A", "x/a.cs", 1), Make("A", "y/b.cs", 2, Severity.Low), Make("B", "x/c.cs", 3)]);

        var rules = FindingQueries.Page(findings, new FindingsOptions(Filter: new FindingFilter(RuleIds: ["a"])), null);
        var severe = FindingQueries.Page(findings, new FindingsOptions(Filter: new FindingFilter(Severities: [Severity.Low])), null);
        var path = FindingQueries.Page(findings, new FindingsOptions(MaxFindings: 1, Filter: new FindingFilter(PathContains: "X/")), "warn");

        Assert.Equal(2, rules.TotalFound);
        Assert.Equal("y/b.cs", Assert.Single(severe.Items).Location.Path);
        Assert.Equal((1, 2, true, "warn"), (path.Count, path.TotalFound, path.Truncated, path.WorkspaceWarning));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1001, 0)]
    [InlineData(10, -1)]
    public void Page_RejectsOutOfRangeArguments(int maxFindings, int offset)
    {
        var exception = Assert.Throws<AuditException>(() => FindingQueries.Page([], new FindingsOptions(maxFindings, offset), null));

        Assert.Equal(ErrorCode.InvalidArgument, exception.Error);
    }
}
