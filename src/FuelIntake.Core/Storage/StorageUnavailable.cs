namespace FuelIntake.Core.Storage;

public enum UnavailableReason
{
    /// <summary>The database is paused (Azure pauses it when nobody has used it for a while) and is starting up.</summary>
    WakingUp,
    /// <summary>The database can't be reached: no internet connection, or the network is in the way.</summary>
    Unreachable,
}

/// <summary>
/// Where the clients are kept can't be used just now, but trying again shortly should work (the database waking up,
/// a network hiccup). Screens wait and retry, telling staff what's happening, instead of failing.
/// </summary>
public sealed class StorageUnavailableException(UnavailableReason reason, Exception? inner = null)
    : Exception(StorageRetry.Explain(reason), inner)
{
    public UnavailableReason Reason { get; } = reason;
}

/// <summary>How long to wait between tries, and when to stop and say so.</summary>
public static class StorageRetry
{
    /// <summary>Waking a paused Azure SQL database usually takes under a minute; stop retrying after this.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(5);

    /// <summary>The wait before try <paramref name="attempt"/> (2, 3…): quick at first, then every half minute.</summary>
    public static TimeSpan DelayBefore(int attempt) => TimeSpan.FromSeconds(attempt switch
    {
        <= 2 => 5,
        <= 4 => 10,
        <= 6 => 15,
        _ => 30,
    });

    public static string Explain(UnavailableReason reason) => reason switch
    {
        UnavailableReason.WakingUp =>
            "The database is waking up: it pauses when nobody has used it for a while, and takes up to a minute to start again.",
        _ => "The database can't be reached just now: check this computer's internet connection (or VPN).",
    };

    /// <summary>The <see cref="StorageUnavailableException"/> behind an error, if that's what it is.</summary>
    public static StorageUnavailableException? Find(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is StorageUnavailableException u) return u;
            if (e is AggregateException agg)
                foreach (var inner in agg.InnerExceptions)
                    if (Find(inner) is { } found) return found;
        }
        return null;
    }
}
