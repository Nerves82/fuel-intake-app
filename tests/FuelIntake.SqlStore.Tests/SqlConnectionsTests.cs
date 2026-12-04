using FuelIntake.Core.Storage;
using FuelIntake.SqlStore;
using Xunit;

namespace FuelIntake.SqlStore.Tests;

public class SqlConnectionsTests
{
    [Fact]
    public void APausedDatabase_IsWakingUp_ANetworkProblemIsUnreachable_OthersAreRealErrors()
    {
        Assert.Equal(UnavailableReason.WakingUp, SqlConnections.Classify([40613]));       // serverless database resuming
        Assert.Equal(UnavailableReason.WakingUp, SqlConnections.Classify([0, 40613]));
        Assert.Equal(UnavailableReason.Unreachable, SqlConnections.Classify([-2]));       // timed out
        Assert.Equal(UnavailableReason.Unreachable, SqlConnections.Classify([11001]));    // server name not found (offline)
        Assert.Null(SqlConnections.Classify([18456]));                                    // login failed: not something waiting fixes
        Assert.Null(SqlConnections.Classify([208]));                                      // invalid object name
    }

    [Fact]
    public async Task NoServer_IsUnreachable_NotARawSqlError()
    {
        // nothing listens on this port: the open fails like a network problem
        var ex = await Assert.ThrowsAsync<StorageUnavailableException>(() =>
            SqlConnections.OpenAsync("Server=tcp:127.0.0.1,1;Database=x;Connect Timeout=2;Encrypt=False;Integrated Security=False;User ID=x;Password=x"));
        Assert.Equal(UnavailableReason.Unreachable, ex.Reason);
    }
}
