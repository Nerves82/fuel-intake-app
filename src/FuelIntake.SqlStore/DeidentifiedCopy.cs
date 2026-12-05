using System.Security.Cryptography;
using FuelIntake.Core.Storage;
using Microsoft.Data.SqlClient;

namespace FuelIntake.SqlStore;

/// <summary>
/// The de-identified PROD → DEV copy (see <see cref="IDeidentifiedCopy"/>). Steve runs it on a NEKCA computer, signed in
/// with his Microsoft account; it never runs anywhere else. Each PROD case becomes the same made-up test client every
/// time (the fake person comes from the case id), so running it again only adds new cases.
/// </summary>
public sealed class DeidentifiedCopy : IDeidentifiedCopy
{
    private readonly CaseRepository prod, dev;
    private readonly string devConnection;

    /// <param name="prodConnection">PROD: read only (reading a case is audited there as a View, as usual).</param>
    /// <param name="devConnection">DEV: where the made-up clients are written.</param>
    /// <param name="devSsns">DEV's SSN key, for the made-up SSNs (000-…).</param>
    public DeidentifiedCopy(string prodConnection, string devConnection, ISsnProtector devSsns, Func<string?> who)
    {
        var (p, d) = (new SqlConnectionStringBuilder(prodConnection), new SqlConnectionStringBuilder(devConnection));
        if (IsProd(d)) throw new InvalidOperationException("The copy's target looks like the PROD database: it only ever writes to DEV.");
        if (string.Equals(p.DataSource, d.DataSource, StringComparison.OrdinalIgnoreCase) && string.Equals(p.InitialCatalog, d.InitialCatalog, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The copy needs two different databases (PROD to read, DEV to write).");
        prod = new CaseRepository(prodConnection, new NeverDecrypt(), who);
        dev = new CaseRepository(devConnection, devSsns, who);
        this.devConnection = devConnection;
        Description = $"PROD database {p.InitialCatalog} on {p.DataSource} → DEV database {d.InitialCatalog} on {d.DataSource}";
    }

    public string Description { get; }

    private static bool IsProd(SqlConnectionStringBuilder b) =>
        b.DataSource.Contains("prod", StringComparison.OrdinalIgnoreCase) || b.InitialCatalog.Contains("prod", StringComparison.OrdinalIgnoreCase);

    public async Task<DeidentifiedCopyReport> RunAsync(bool dryRun, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        int copied = 0, already = 0, empty = 0, refused = 0;
        // DEV gets the app's latest tables first (only ever DEV: the constructor refuses a PROD target)
        progress?.Report("Updating DEV's tables");
        try { await SqlSchema.ApplyAsync(devConnection, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException("Couldn't update the DEV database's tables, so nothing was copied: " + ex.Message, ex);
        }
        await using var from = await prod.OpenAsync(ct);
        await using var to = await dev.OpenAsync(ct);
        var cases = (await prod.ListAsync(from, ct)).OrderBy(c => c.CaseId).ToList();
        for (var i = 0; i < cases.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Case {i + 1} of {cases.Count}");
            var c = cases[i];
            if (c.IsEmpty) { empty++; continue; }
            var real = await prod.LoadAsync(from, c, ct);
            if (real is null) { empty++; continue; }
            var seed = Seed(c.CaseId);
            var fake = Deidentify.Copy(real, seed);
            var folder = Deidentify.FolderName(fake, seed);
            if (DataGuard.Problem(DatabaseKind.Dev, folder, fake) is not null) { refused++; continue; }
            if (await dev.FindByFolderAsync(to, null, folder, ct) is not null) { already++; continue; }
            if (!dryRun)
            {
                await using var tx = await dev.BeginAsync(to, ct);
                await dev.SaveAsync(to, tx, null, folder, fake, import: true, ct);
                await tx.CommitAsync(ct);
            }
            copied++;
        }
        return new DeidentifiedCopyReport(dryRun, cases.Count, copied, already, empty, refused);
    }

    /// <summary>The same made-up person for the same PROD case, every run.</summary>
    public static int Seed(Guid caseId) => BitConverter.ToInt32(SHA256.HashData(caseId.ToByteArray()), 0) & int.MaxValue;

    /// <summary>
    /// PROD's SSNs are never decrypted (the copy doesn't need the Key Vault key): a member who has one gets a marker,
    /// which the copy replaces with a made-up 000- number.
    /// </summary>
    private sealed class NeverDecrypt : ISsnProtector
    {
        public byte[] Protect(string ssn) => throw new InvalidOperationException("The de-identified copy never writes to PROD.");
        public string Unprotect(byte[] cipher) => "000000000";
    }
}
