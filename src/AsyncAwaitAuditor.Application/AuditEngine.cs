using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Roslyn;
using AsyncAwaitAuditor.Rules;
using Microsoft.CodeAnalysis;

namespace AsyncAwaitAuditor.Application;

public static class AuditEngine
{
    private static readonly IRulePack[] Packs = [new BlockingRulePack(), new TaskConsumptionRulePack(), new CancellationRulePack(), new LifetimeRulePack(), new DisposalRulePack(), new IoRulePack(), new ConcurrencyRulePack()];

    public static async Task<IReadOnlyList<Finding>> AnalyzeAsync(Compilation compilation, string rootDirectory, IReadOnlyCollection<AuditProfile> profiles, bool includeTestCode, CancellationToken cancellationToken)
    {
        var active = Packs.Where(pack => profiles.Contains(pack.Profile)).ToList();
        var findings = new List<Finding>();
        foreach (var context in await SourceTrees.LoadAsync(compilation, rootDirectory, includeTestCode, cancellationToken))
        {
            foreach (var pack in active)
            {
                findings.AddRange(pack.Analyze(context));
            }
        }

        return findings;
    }
}
