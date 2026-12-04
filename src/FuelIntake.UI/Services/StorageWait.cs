using FuelIntake.Core.Storage;

namespace FuelIntake.UI.Services;

/// <summary>
/// Runs a load that needs the database, and while the database is waking up (or can't be reached for a moment) waits
/// and tries again by itself, with a countdown for the screen. Gives up after <see cref="StorageRetry.GiveUpAfter"/>.
/// </summary>
public sealed class StorageWait(Action changed) : IDisposable
{
    private CancellationTokenSource? delay;
    private bool disposed;

    /// <summary>What's wrong while waiting; null when not waiting.</summary>
    public StorageUnavailableException? Problem { get; private set; }

    /// <summary>Tries made so far.</summary>
    public int Attempts { get; private set; }

    public DateTimeOffset? Started { get; private set; }
    public DateTimeOffset? NextTry { get; private set; }

    public bool Waiting => Problem is not null;

    public int SecondsToNextTry => NextTry is { } n ? Math.Max(0, (int)Math.Ceiling((n - DateTimeOffset.Now).TotalSeconds)) : 0;

    public TimeSpan WaitingFor => Started is { } s ? DateTimeOffset.Now - s : TimeSpan.Zero;

    /// <summary>
    /// Runs <paramref name="load"/> until it works. Returns null when it did; otherwise the error to show (anything
    /// that isn't the database being unavailable, or still unavailable after <see cref="StorageRetry.GiveUpAfter"/>).
    /// </summary>
    public async Task<Exception?> RunAsync(Func<Task> load)
    {
        Started = DateTimeOffset.Now; Attempts = 0; Problem = null;
        while (!disposed)
        {
            Attempts++;
            try
            {
                await load();
                Problem = null; NextTry = null;
                changed();
                return null;
            }
            catch (Exception ex)
            {
                if (StorageRetry.Find(ex) is not { } unavailable || WaitingFor >= StorageRetry.GiveUpAfter)
                {
                    Problem = null; NextTry = null;
                    changed();
                    return ex;
                }
                Problem = unavailable;
                var wait = StorageRetry.DelayBefore(Attempts + 1);
                NextTry = DateTimeOffset.Now + wait;
                changed();
                await CountDownAsync(wait);
            }
        }
        return null;
    }

    /// <summary>"Try now": skip the rest of the wait.</summary>
    public void TryNow() => delay?.Cancel();

    private async Task CountDownAsync(TimeSpan wait)
    {
        using var cts = new CancellationTokenSource(wait);
        delay = cts;
        try
        {
            // the countdown on screen moves every second
            while (!cts.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cts.Token);
                changed();
            }
        }
        catch (OperationCanceledException) { }
        finally { delay = null; }
    }

    public void Dispose()
    {
        disposed = true;
        delay?.Cancel();
    }
}
