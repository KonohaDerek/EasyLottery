using EasyLotteryCardHub.Data;
using Microsoft.EntityFrameworkCore;

namespace EasyLotteryCardHub.Tests;

[TestClass]
[TestCategory("Unit")]
[DoNotParallelize]
public sealed class HubDbContextFactoryUnitTests
{
    private const string PrimaryVariable = "ConnectionStrings__CardHub";
    private const string DesignTimeVariable = "CARDHUB_DESIGNTIME_CONNECTION";
    private const string PrimaryConnection = "Host=127.0.0.1;Database=card_hub_primary_test;Username=example_user;Password=fake-designtime-password";
    private const string DesignTimeConnection = "Host=127.0.0.1;Database=card_hub_designtime_test;Username=example_user;Password=fake-designtime-password";

    [TestMethod]
    [DataRow(null, null)]
    [DataRow(null, "")]
    [DataRow(null, " \t ")]
    [DataRow("", null)]
    [DataRow("", "")]
    [DataRow("", " \t ")]
    [DataRow(" \t ", null)]
    [DataRow(" \t ", "")]
    [DataRow(" \t ", " \t ")]
    public void MissingConnectionsThrowWithDesignTimeConfigurationHint(string? primary, string? designTime)
    {
        var previousPrimary = Environment.GetEnvironmentVariable(PrimaryVariable);
        var previousDesignTime = Environment.GetEnvironmentVariable(DesignTimeVariable);
        try
        {
            Environment.SetEnvironmentVariable(PrimaryVariable, primary);
            Environment.SetEnvironmentVariable(DesignTimeVariable, designTime);

            var exception = Assert.ThrowsExactly<InvalidOperationException>(
                () => new HubDbContextFactory().CreateDbContext([]));

            StringAssert.Contains(exception.Message, DesignTimeVariable);
        }
        finally
        {
            Environment.SetEnvironmentVariable(PrimaryVariable, previousPrimary);
            Environment.SetEnvironmentVariable(DesignTimeVariable, previousDesignTime);
        }
    }

    [TestMethod]
    [DataRow(PrimaryConnection, null, PrimaryConnection)]
    [DataRow(null, DesignTimeConnection, DesignTimeConnection)]
    [DataRow("", DesignTimeConnection, DesignTimeConnection)]
    [DataRow(" \t ", DesignTimeConnection, DesignTimeConnection)]
    [DataRow(PrimaryConnection, DesignTimeConnection, PrimaryConnection)]
    public void ConfiguredConnectionsCreateContextInLookupOrder(string? primary, string? designTime, string expected)
    {
        var previousPrimary = Environment.GetEnvironmentVariable(PrimaryVariable);
        var previousDesignTime = Environment.GetEnvironmentVariable(DesignTimeVariable);
        try
        {
            Environment.SetEnvironmentVariable(PrimaryVariable, primary);
            Environment.SetEnvironmentVariable(DesignTimeVariable, designTime);

            using var context = new HubDbContextFactory().CreateDbContext([]);

            Assert.IsNotNull(context);
            Assert.AreEqual(expected, context.Database.GetConnectionString());
        }
        finally
        {
            Environment.SetEnvironmentVariable(PrimaryVariable, previousPrimary);
            Environment.SetEnvironmentVariable(DesignTimeVariable, previousDesignTime);
        }
    }
}
