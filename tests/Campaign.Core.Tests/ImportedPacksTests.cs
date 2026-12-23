using Campaign.Core.Contracts;

namespace Campaign.Core.Tests;

/// <summary>The shipped packs load, and every contract a requirement waits for is there.</summary>
public class ImportedPacksTests
{
    [Fact]
    public void ShippedPacksLoad()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KSA-Reprogrammed.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var files = Directory.GetFiles(Path.Combine(dir.FullName, "content", "contracts"), "*.json").Order().ToList();
        var catalog = ContractCatalog.Load(files.Select(f => (f, File.ReadAllText(f))));
        Assert.Contains(catalog.Contracts, contract => contract.Pack == "Stock");
        Assert.Contains(catalog.Contracts, contract => contract.Pack == "Telescopes");
        Assert.DoesNotContain(catalog.Contracts, contract => contract.Pack == "CareerEvolution");
        var ids = catalog.Contracts.Select(c => c.Id).ToHashSet();
        Assert.All(catalog.Contracts.SelectMany(c => c.Requirements ?? []).SelectMany(Flatten).OfType<Completed>(),
            r => Assert.Contains(r.Contract, ids));
    }

    private static IEnumerable<Requirement> Flatten(Requirement r) => r switch
    {
        AnyOf any => any.Of.SelectMany(Flatten).Prepend(r),
        AllOf all => all.Of.SelectMany(Flatten).Prepend(r),
        _ => [r]
    };
}
