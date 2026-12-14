using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Core;

namespace AsyncAwaitAuditor.Tests.Unit;

public class RuleCatalogTests
{
    [Fact]
    public void EveryCatalogEntryHasAUniqueIdFromRuleIds()
    {
        var entries = typeof(RuleCatalog).GetProperties().Where(property => property.PropertyType == typeof(RuleInfo)).Select(property => (RuleInfo)property.GetValue(null)!).ToList();
        var declared = typeof(RuleIds).GetFields().Select(field => (string)field.GetRawConstantValue()!).ToHashSet();

        Assert.Equal(entries.Count, entries.Select(rule => rule.Id).Distinct().Count());
        Assert.All(entries, rule => Assert.Contains(rule.Id, declared));
        Assert.All(entries, rule => Assert.False(string.IsNullOrWhiteSpace(rule.Recommendation)));
    }
}
