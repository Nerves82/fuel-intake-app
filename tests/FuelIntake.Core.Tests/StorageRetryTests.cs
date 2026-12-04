using FuelIntake.Core.Storage;
using Xunit;

namespace FuelIntake.Core.Tests;

public class StorageRetryTests
{
    [Fact]
    public void Waits_QuickAtFirst_ThenEveryHalfMinute()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), StorageRetry.DelayBefore(2));
        Assert.Equal(TimeSpan.FromSeconds(10), StorageRetry.DelayBefore(4));
        Assert.Equal(TimeSpan.FromSeconds(15), StorageRetry.DelayBefore(6));
        Assert.Equal(TimeSpan.FromSeconds(30), StorageRetry.DelayBefore(20));
        // a database waking up (under a minute) is covered well before giving up
        var waited = Enumerable.Range(2, 6).Sum(a => StorageRetry.DelayBefore(a).TotalSeconds);
        Assert.True(waited >= 60 && StorageRetry.GiveUpAfter >= TimeSpan.FromMinutes(3));
    }

    [Fact]
    public void FindsTheReason_InsideOtherErrors()
    {
        var waking = new StorageUnavailableException(UnavailableReason.WakingUp);
        Assert.Same(waking, StorageRetry.Find(waking));
        Assert.Same(waking, StorageRetry.Find(new InvalidOperationException("outer", waking)));
        Assert.Same(waking, StorageRetry.Find(new AggregateException(new Exception("other"), waking)));
        Assert.Null(StorageRetry.Find(new InvalidOperationException("not the database")));
        Assert.Null(StorageRetry.Find(null));
    }

    [Fact]
    public void Messages_SayWhatsHappening_InPlainWords()
    {
        Assert.Contains("waking up", new StorageUnavailableException(UnavailableReason.WakingUp).Message);
        Assert.Contains("internet", new StorageUnavailableException(UnavailableReason.Unreachable).Message);
    }
}
