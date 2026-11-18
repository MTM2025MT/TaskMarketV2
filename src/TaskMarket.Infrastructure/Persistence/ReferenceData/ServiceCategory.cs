namespace TaskMarket.Infrastructure.Persistence.ReferenceData;

/// <summary>
/// Service category (D-039): seeded reference data, not an aggregate. Tasks and contractor skills refer to it by id.
/// </summary>
public sealed class ServiceCategory
{
    public int Id { get; private set; }
    public string Name { get; private set; } = null!;

    private ServiceCategory() { } // EF Core

    public ServiceCategory(int id, string name)
    {
        Id = id;
        Name = name;
    }

    /// <summary>Initial categories, inserted by the migration.</summary>
    public static readonly IReadOnlyList<ServiceCategory> Seed =
    [
        new(1, "Plumbing"),
        new(2, "Electrical"),
        new(3, "Cleaning"),
        new(4, "Painting"),
        new(5, "Carpentry"),
        new(6, "Moving"),
        new(7, "Gardening"),
        new(8, "Appliance repair"),
        new(9, "Heating and cooling"),
        new(10, "Handyman"),
    ];
}
