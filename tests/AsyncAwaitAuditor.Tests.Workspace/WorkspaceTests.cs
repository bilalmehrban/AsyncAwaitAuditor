using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Application;
using AsyncAwaitAuditor.Roslyn;

namespace AsyncAwaitAuditor.Tests.Workspace;

public sealed class WorkspaceTests : IDisposable
{
    private static readonly AuditProfile[] Blocking = [AuditProfile.Blocking];

    private readonly SampleSolutionCopy sample = new();
    private readonly SessionStore sessions = new();

    [Fact]
    public async Task LoadSlnx_ThenFindBlockingCalls_ReturnsThreeSemanticFindings()
    {
        var session = await LoadAsync();

        var page = await AuditService.FindAsync(session, Blocking, new FindingsOptions(), CancellationToken.None);

        Assert.False(session.Incomplete, string.Join(" | ", session.Diagnostics.Select(d => d.Message)) + session.WorkspaceWarning());
        Assert.Equal(3, page.TotalFound);
        Assert.Equal([RuleIds.BlockingResult, RuleIds.BlockingWait, RuleIds.SyncOverAsyncUnwrap], page.Items.Select(finding => finding.RuleId));
        Assert.All(page.Items, finding => Assert.Equal("Sample/Blocking.cs", finding.Location.Path));
        Assert.Null(page.WorkspaceWarning);
    }

    [Fact]
    public async Task Paging_ReportsTruncation()
    {
        var session = await LoadAsync();

        var page = await AuditService.FindAsync(session, Blocking, new FindingsOptions(MaxFindings: 2), CancellationToken.None);

        Assert.Equal((2, 3, true, 2), (page.Count, page.TotalFound, page.Truncated, page.Limit));
    }

    [Fact]
    public async Task AuditIsReadOnly_NoSourceFileChanges()
    {
        var before = sample.Snapshot();
        var session = await LoadAsync();
        await AuditService.FindAsync(session, Blocking, new FindingsOptions(), CancellationToken.None);

        Assert.Equal(before, sample.Snapshot());
    }

    [Fact]
    public async Task EditedFile_MakesSessionStale()
    {
        var session = await LoadAsync();
        File.SetLastWriteTimeUtc(Path.Combine(sample.Directory, "Sample", "Blocking.cs"), DateTime.UtcNow.AddMinutes(5));

        Assert.Equal(ErrorCode.StaleSession, Assert.Throws<AuditException>(() => sessions.GetFresh(session.SessionId)).Error);
    }

    [Fact]
    public void UnknownSession_IsStaleSession() =>
        Assert.Equal(ErrorCode.StaleSession, Assert.Throws<AuditException>(() => sessions.GetFresh("s-nope")).Error);

    [Theory]
    [InlineData("", ErrorCode.InvalidArgument)]
    [InlineData("C:/does/not/exist.sln", ErrorCode.FileNotFound)]
    [InlineData("C:/does/not/exist.csproj", ErrorCode.InvalidArgument)]
    public async Task BadSolutionPath_ThrowsTypedError(string path, ErrorCode expected)
    {
        var exception = await Assert.ThrowsAsync<AuditException>(() => new SolutionLoader().LoadAsync(path, CancellationToken.None));

        Assert.Equal(expected, exception.Error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public async Task MaxFindingsOutOfRange_IsInvalidArgument(int maxFindings)
    {
        var session = await LoadAsync();

        var exception = await Assert.ThrowsAsync<AuditException>(() => AuditService.FindAsync(session, Blocking, new FindingsOptions(maxFindings), CancellationToken.None));

        Assert.Equal(ErrorCode.InvalidArgument, exception.Error);
    }

    public void Dispose()
    {
        sessions.Dispose();
        sample.Dispose();
    }

    private async Task<WorkspaceSession> LoadAsync()
    {
        var session = await new SolutionLoader().LoadAsync(sample.SolutionPath, CancellationToken.None);
        sessions.Add(session);
        return session;
    }
}
