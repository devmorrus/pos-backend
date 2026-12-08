using MorrusPOS.Infrastructure.Persistence;

namespace MorrusPOS.UnitTests;

public class MigrationHistoryGuardTests
{
    [Fact]
    public void EmptyDatabase_AllowsInitialMigration()
        => MigrationHistoryGuard.Validate([], ["001_Initial"]);

    [Fact]
    public void KnownHistory_AllowsPendingMigrations()
        => MigrationHistoryGuard.Validate(["001_Initial"], ["001_Initial", "002_Update"]);

    [Fact]
    public void CurrentDatabase_AllowsStartup()
        => MigrationHistoryGuard.Validate(["001_Initial"], ["001_Initial"]);

    [Fact]
    public void MigrationFromAnotherBranch_RejectsDatabaseEvenWithSameLatestMigration()
    {
        var error = Assert.Throws<InvalidOperationException>(() => MigrationHistoryGuard.Validate(
            ["001_Initial", "002_StockLocations", "003_RefreshTokens"],
            ["001_Initial", "003_RefreshTokens"]));

        Assert.Contains("002_StockLocations", error.Message);
        Assert.Contains("Jangan reset database", error.Message);
    }
}
