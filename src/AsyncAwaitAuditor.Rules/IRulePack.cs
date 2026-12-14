using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Rules;

public interface IRulePack
{
    AuditProfile Profile { get; }

    IEnumerable<Finding> Analyze(TreeContext context);
}
