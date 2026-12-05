namespace FuelIntake.Core.Storage;

/// <summary>A client folder the import couldn't copy, and why. Shown on screen only (never logged).</summary>
public sealed record ImportProblem(string Folder, string Message);

/// <summary>What an import did, or (dry run) would do.</summary>
/// <param name="Folders">Client folders looked at.</param>
/// <param name="NotForThisDatabase">Folders that stay in intake.json (DEV takes test clients only, PROD real clients only).</param>
/// <param name="NoRecord">Folders without an intake.json (nothing to copy).</param>
/// <param name="AlreadyInDatabase">Already copied earlier: never overwritten.</param>
/// <param name="Copied">Copied now, or (dry run) ready to copy.</param>
/// <param name="ListsCopied">Lists copied now, or (dry run) that would be: staff, vendors, settings, compliance.</param>
/// <param name="ListsAlreadyThere">Lists the database already has: left as they are.</param>
/// <param name="CopiesFiles">True when clients move out of their folders completely: each folder's files (PDFs, scans,
/// consent forms) are copied too, and folders without an intake.json are copied as well (names and files).</param>
/// <param name="FilesCopied">Files copied now, or (dry run) that would be.</param>
public sealed record ImportReport(
    bool DryRun,
    int Folders,
    int NotForThisDatabase,
    int NoRecord,
    int AlreadyInDatabase,
    int Copied,
    IReadOnlyList<string> ListsCopied,
    IReadOnlyList<string> ListsAlreadyThere,
    IReadOnlyList<ImportProblem> Problems,
    bool CopiesFiles = false,
    int FilesCopied = 0);

/// <summary>
/// Copies client records (intake.json) and the shared lists from the client files folder into the database. Runs on
/// the staff member's computer, so client data goes straight from SharePoint to the database. Safe to run again: anything
/// already in the database is skipped, nothing is overwritten, and intake.json files are left in place.
/// </summary>
public interface IDatabaseImport
{
    /// <summary>"PROD database nekca_fuel on nekca-client-server…" — shown before anyone presses Import.</summary>
    string Target { get; }

    bool IsProduction { get; }

    Task<ImportReport> RunAsync(bool dryRun, IProgress<string>? progress = null, CancellationToken ct = default);
}

/// <summary>
/// What a de-identified copy did, or (dry run) would do. Counts only: no names, so the report can be shared.
/// </summary>
/// <param name="Cases">Fuel Intake cases read from PROD.</param>
/// <param name="Copied">Copied to DEV as made-up test clients now, or (dry run) ready to copy.</param>
/// <param name="AlreadyInDev">Copied on an earlier run (same made-up client): left as it is.</param>
/// <param name="Empty">Cases with no application saved yet: nothing to copy.</param>
/// <param name="Refused">Copies the DEV safety check refused (it would have looked like real data).</param>
public sealed record DeidentifiedCopyReport(bool DryRun, int Cases, int Copied, int AlreadyInDev, int Empty, int Refused);

/// <summary>
/// Copies PROD's Fuel Intake applications into DEV with every name, SSN, phone, email, street address and birth date
/// replaced by made-up ones (<see cref="Deidentify"/>), so the whole system can be tested on realistic cases without
/// real client data. Reads PROD, writes only DEV. Real SSNs are never decrypted. Files (scans, PDFs) are never copied.
/// </summary>
public interface IDeidentifiedCopy
{
    /// <summary>"PROD database … → DEV database …", shown before anyone presses Copy.</summary>
    string Description { get; }

    Task<DeidentifiedCopyReport> RunAsync(bool dryRun, IProgress<string>? progress = null, CancellationToken ct = default);
}
