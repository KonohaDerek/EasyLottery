using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EasyLotteryCardHub.Data;

public sealed class HubDbContextFactory : IDesignTimeDbContextFactory<HubDbContext>
{
    public HubDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__CardHub");
        if (string.IsNullOrWhiteSpace(connectionString))
            connectionString = Environment.GetEnvironmentVariable("CARDHUB_DESIGNTIME_CONNECTION");

        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "Set ConnectionStrings__CardHub or CARDHUB_DESIGNTIME_CONNECTION before running design-time EF commands.");

        var options = new DbContextOptionsBuilder<HubDbContext>().UseNpgsql(connectionString).Options;
        return new HubDbContext(options);
    }
}
