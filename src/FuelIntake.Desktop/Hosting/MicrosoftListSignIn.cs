using System.IO;
using System.Net.Http;
using Azure.Core;
using Azure.Identity;
using FuelIntake.Core.MicrosoftLists;

namespace FuelIntake.Desktop.Hosting;

/// <summary>
/// Connects to the Fuel Team Vendor List as the person using this computer: a Microsoft sign-in in the browser the first
/// time, silent after that until Microsoft asks again. Only the account (no secrets) is remembered in a file in
/// %LOCALAPPDATA%; the tokens go in the Windows credential cache. Same sign-in as NEKCA CRM's call log List.
/// </summary>
public sealed class MicrosoftListSignIn : IMicrosoftListConnector
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly string accountFile = Path.Combine(StartupLog.AppDataFolder, "microsoft-list-account.json");
    private SignInGate? credential;
    private string? credentialFor;
    private readonly Lock gate = new();

    public IListClient Connect(VendorListSettings settings)
    {
        var signIn = SignIn(settings);
        var scopes = settings.Scopes.ToArray();
        return new GraphListClient(Http, settings, async ct => (await signIn.GetTokenAsync(new TokenRequestContext(scopes), ct)).Token);
    }

    private SignInGate SignIn(VendorListSettings s)
    {
        lock (gate)
        {
            var key = $"{s.SignInClientId}|{s.TenantId}";
            if (credential is not null && credentialFor == key) return credential;
            AuthenticationRecord? record = null;
            try
            {
                if (File.Exists(accountFile))
                {
                    using var stream = File.OpenRead(accountFile);
                    record = AuthenticationRecord.Deserialize(stream);
                    if (!string.Equals(record.ClientId, s.SignInClientId, StringComparison.OrdinalIgnoreCase)) record = null;
                }
            }
            catch (Exception ex) { StartupLog.Write("The remembered Microsoft account (vendor List) couldn't be read; signing in again", ex); }

            var browser = new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions
            {
                ClientId = s.SignInClientId,
                TenantId = s.TenantId,
                RedirectUri = new Uri("http://localhost"),
                TokenCachePersistenceOptions = new TokenCachePersistenceOptions { Name = "FuelIntake.Lists" },
                AuthenticationRecord = record,
            });
            credentialFor = key;
            return credential = new SignInGate(browser, record is not null, accountFile);
        }
    }

    /// <summary>
    /// One token request at a time, so two requests never open two browser sign-ins. The first one on this computer
    /// does the browser sign-in, remembers the account and brings Fuel Intake back to the front; a sign-in nobody
    /// finishes gives up after a few minutes instead of hanging.
    /// </summary>
    private sealed class SignInGate(InteractiveBrowserCredential browser, bool remembered, string accountFile)
    {
        private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(3);
        private readonly SemaphoreSlim gate = new(1, 1);
        private bool signedIn = remembered;

        public async Task<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(SignInTimeout);
                try
                {
                    if (!signedIn)
                    {
                        var r = await browser.AuthenticateAsync(context, timeout.Token).ConfigureAwait(false);
                        signedIn = true;
                        Remember(r);
                        BringAppToFront();
                    }
                    return await browser.GetTokenAsync(context, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException("The Microsoft sign-in timed out.");
                }
            }
            finally { gate.Release(); }
        }

        private void Remember(AuthenticationRecord r)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(accountFile)!);
                using var stream = File.Create(accountFile);
                r.Serialize(stream);
            }
            catch (Exception ex) { StartupLog.Write("Couldn't remember the Microsoft account (vendor List)", ex); }
        }

        private static void BringAppToFront() =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (System.Windows.Application.Current.MainWindow is not { } w) return;
                if (w.WindowState == System.Windows.WindowState.Minimized) w.WindowState = System.Windows.WindowState.Normal;
                w.Activate();
            });
    }
}
