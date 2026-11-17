using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace TaskMarket.Infrastructure.Persistence;

/// <summary>Used only by `dotnet ef` so migrations do not need the full API host (or its secrets).</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("TASKMARKET_DESIGN_CONNECTION")
            ?? "Server=(localdb)\\MSSQLLocalDB;Database=TaskMarket;Trusted_Connection=True;TrustServerCertificate=True";

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(connectionString).Options;
        return new AppDbContext(options);
    }
}
