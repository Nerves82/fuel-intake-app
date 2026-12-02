using Azure.Core;
using Azure.Identity;
using Microsoft.Data.SqlClient;

namespace FuelIntake.SqlStore;

/// <summary>
/// One Microsoft sign-in for the database, Key Vault and file storage. Without this, the database driver signs in on its
/// own and Key Vault and storage share another, so staff see several browser sign-ins every time the app starts.
/// <para>
/// <see cref="UseRemembered"/> (the desktop app) also remembers the sign-in between runs: the tokens go in the Windows
/// credential cache (encrypted for that Windows user, like Office's), and the account it was (no secrets) in a small file,
/// so later starts sign in silently until Microsoft asks again.
/// </para>
/// </summary>
public static class SignIn
{
    private static TokenCredential? credential;

    /// <summary>The shared sign-in (a plain browser sign-in until <see cref="UseRemembered"/> is called).</summary>
    public static TokenCredential Credential => credential ??= new InteractiveBrowserCredential();

    /// <summary>
    /// Makes every database connection with "Authentication=Active Directory Interactive" use the shared sign-in, and
    /// remembers it in <paramref name="accountFile"/> plus the Windows credential cache. Call once, before connecting.
    /// </summary>
    public static void UseRemembered(string accountFile, Action<string>? log = null)
    {
        AuthenticationRecord? record = null;
        try
        {
            if (File.Exists(accountFile))
            {
                using var s = File.OpenRead(accountFile);
                record = AuthenticationRecord.Deserialize(s);
            }
        }
        catch (Exception ex) { log?.Invoke("sign-in: the remembered account couldn't be read, signing in again (" + ex.GetType().Name + ")"); }

        var browser = new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions
        {
            TokenCachePersistenceOptions = new TokenCachePersistenceOptions { Name = "FuelIntake" },
            AuthenticationRecord = record,
        });
        credential = new OneAtATime(browser, record is not null ? null : async (context, ct) =>
        {
            // first sign-in on this computer: remember which account it was
            var r = await browser.AuthenticateAsync(context, ct);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(accountFile)!);
                await using var s = File.Create(accountFile);
                await r.SerializeAsync(s, ct);
            }
            catch (Exception ex) { log?.Invoke("sign-in: couldn't remember the account (" + ex.GetType().Name + ")"); }
        });
        SqlAuthenticationProvider.SetProvider(SqlAuthenticationMethod.ActiveDirectoryInteractive, new DatabaseSignIn(credential));
        log?.Invoke("sign-in: one Microsoft sign-in for the database, Key Vault and storage" + (record is null ? " (first time on this computer)" : " (remembered)"));
    }

    /// <summary>"https://database.windows.net/" → "https://database.windows.net/.default".</summary>
    public static string ScopeFor(string resource) => resource.TrimEnd('/') + "/.default";

    /// <summary>Hands the database driver tokens from the shared sign-in.</summary>
    public sealed class DatabaseSignIn(TokenCredential signIn) : SqlAuthenticationProvider
    {
        public override bool IsSupported(SqlAuthenticationMethod method) => method == SqlAuthenticationMethod.ActiveDirectoryInteractive;

        public override async Task<SqlAuthenticationToken> AcquireTokenAsync(SqlAuthenticationParameters parameters)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(parameters.ConnectionTimeout, 120)));
            var token = await signIn.GetTokenAsync(new TokenRequestContext([ScopeFor(parameters.Resource)]), cts.Token);
            return new SqlAuthenticationToken(token.Token, token.ExpiresOn);
        }
    }

    /// <summary>
    /// One token request at a time, so two parts of the app starting together can't open two browser sign-ins; the first
    /// request runs <paramref name="first"/> (the first-time sign-in) before anything else.
    /// </summary>
    public sealed class OneAtATime(TokenCredential inner, Func<TokenRequestContext, CancellationToken, Task>? first) : TokenCredential
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private Func<TokenRequestContext, CancellationToken, Task>? pending = first;

        public override AccessToken GetToken(TokenRequestContext context, CancellationToken ct) =>
            GetTokenAsync(context, ct).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                if (pending is { } signInFirst)
                {
                    await signInFirst(context, ct);
                    pending = null;
                }
                return await inner.GetTokenAsync(context, ct);
            }
            finally { gate.Release(); }
        }
    }
}
