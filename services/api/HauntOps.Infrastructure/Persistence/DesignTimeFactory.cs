using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HauntOps.Infrastructure.Persistence;

/// <summary>Used only by `dotnet ef` to generate migrations. It never connects to a database.</summary>
public class DesignTimeFactory : IDesignTimeDbContextFactory<HauntOpsDbContext>
{
    public HauntOpsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<HauntOpsDbContext>()
            .UseNpgsql("Host=localhost;Database=design_time_only", n => n.MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention()
            .Options;
        return new HauntOpsDbContext(options);
    }
}
