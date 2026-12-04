using FuelIntake.Core.Storage;
using Microsoft.Data.SqlClient;

namespace FuelIntake.SqlStore;

/// <summary>
/// Opening a connection to the database. A paused Azure SQL database (it pauses when idle) or a network problem
/// comes back as <see cref="StorageUnavailableException"/>, so screens can wait and retry with a plain message instead
/// of showing a SQL error.
/// </summary>
public static class SqlConnections
{
    public static async Task<SqlConnection> OpenAsync(string connectionString, CancellationToken ct = default)
    {
        var conn = new SqlConnection(connectionString);
        try
        {
            await conn.OpenAsync(ct);
            return conn;
        }
        catch (SqlException ex) when (Classify(ex) is { } reason)
        {
            await conn.DisposeAsync();
            throw new StorageUnavailableException(reason, ex);
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Whether a failed open is worth waiting out: the database waking up, or the network. A connection-level network
    /// failure ("A network-related or instance-specific error…") carries a provider error number (0, 35, 258 "wait
    /// timed out"…) with severity 20, or a socket error underneath.
    /// </summary>
    public static UnavailableReason? Classify(SqlException ex)
    {
        var numbers = ex.Errors.Cast<SqlError>().Select(e => e.Number).Append(ex.Number).ToList();
        if (Classify(numbers) is { } reason) return reason;
        var connectionLevel = ex.Class >= 20 && numbers.Any(n => n is 0 or 35 or 258);
        var socket = false;
        for (Exception? e = ex.InnerException; e is not null; e = e.InnerException)
            if (e is System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception or TimeoutException) socket = true;
        return connectionLevel || socket ? UnavailableReason.Unreachable : null;
    }

    /// <summary>SQL error numbers that mean "try again shortly".</summary>
    public static UnavailableReason? Classify(IEnumerable<int> numbers)
    {
        var list = numbers.ToList();
        if (list.Any(Waking.Contains)) return UnavailableReason.WakingUp;
        if (list.Any(Network.Contains)) return UnavailableReason.Unreachable;
        return null;
    }

    // 40613: database not currently available (a paused serverless database starting up); the rest are Azure SQL's
    // "busy / moving / reconfiguring, retry" errors
    private static readonly HashSet<int> Waking = [40613, 40197, 40501, 40540, 40544, 40549, 40550, 40551, 40552, 40553, 49918, 49919, 49920, 10928, 10929];

    // -2 / 258 timeout; 53/11001 server not found (offline, DNS); 64, 121, 233, 10053, 10054, 10060, 10061: connection dropped,
    // refused or timed out on the network
    private static readonly HashSet<int> Network = [-2, 53, 64, 121, 233, 258, 10053, 10054, 10060, 10061, 11001];
}
