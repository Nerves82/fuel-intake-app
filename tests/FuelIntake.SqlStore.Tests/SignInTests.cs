using Azure.Core;

namespace FuelIntake.SqlStore.Tests;

public class SignInTests
{
    [Fact]
    public void Database_scope_from_the_driver_resource()
    {
        Assert.Equal("https://database.windows.net/.default", SignIn.ScopeFor("https://database.windows.net/"));
        Assert.Equal("https://database.windows.net/.default", SignIn.ScopeFor("https://database.windows.net"));
    }

    [Fact]
    public async Task First_sign_in_happens_once_even_when_requests_arrive_together()
    {
        var inner = new CountingCredential();
        var firstTimes = 0;
        var one = new SignIn.OneAtATime(inner, async (_, _) => { Interlocked.Increment(ref firstTimes); await Task.Delay(50); });
        var context = new TokenRequestContext(["https://vault.azure.net/.default"]);

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => one.GetTokenAsync(context, default).AsTask()));

        Assert.Equal(1, firstTimes);
        Assert.Equal(5, inner.Calls);
        Assert.Equal(1, inner.MaxAtOnce);   // never two sign-ins at the same time
    }

    private sealed class CountingCredential : TokenCredential
    {
        private int now;
        public int Calls, MaxAtOnce;

        public override AccessToken GetToken(TokenRequestContext context, CancellationToken ct) => GetTokenAsync(context, ct).AsTask().Result;

        public override async ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct)
        {
            var n = Interlocked.Increment(ref now);
            MaxAtOnce = Math.Max(MaxAtOnce, n);
            Interlocked.Increment(ref Calls);
            await Task.Delay(10, ct);
            Interlocked.Decrement(ref now);
            return new AccessToken("fake-token", DateTimeOffset.UtcNow.AddHours(1));
        }
    }
}
