using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Roslyn;

public interface IRulePack
{
    AuditProfile Profile { get; }

    IEnumerable<Finding> Analyze(TreeContext context);
}
