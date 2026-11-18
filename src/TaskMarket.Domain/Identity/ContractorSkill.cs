namespace TaskMarket.Domain.Identity;

/// <summary>One service category a contractor works in. Part of the ContractorProfile aggregate (D-063).</summary>
public sealed class ContractorSkill
{
    public Guid ContractorProfileId { get; private set; }
    public int CategoryId { get; private set; }

    private ContractorSkill() { } // EF Core

    internal ContractorSkill(Guid contractorProfileId, int categoryId)
    {
        ContractorProfileId = contractorProfileId;
        CategoryId = categoryId;
    }
}
