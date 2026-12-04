using FuelIntake.Core.Model;

namespace FuelIntake.Core.Packets;

/// <summary>
/// Forms the client signs. A PDF the app saves with any of them in it is "waiting for the signed copy" until staff add
/// the signed scan: that scan then takes the PDF's place (same name, so the GoEngage upload packets pick it up), and
/// the unsigned version is gone; the app can print it again any time from the client's answers.
/// </summary>
public static class Signing
{
    /// <summary>Forms with a line for the client's signature (Steve: not ACCESS, the Fuel Order or the Pledge).</summary>
    public static bool NeedsSignature(FormId f) =>
        f is FormId.IntakePage1 or FormId.IntakePage2 or FormId.Application or FormId.IncomeExpense or FormId.EligibilityReview201SF;

    /// <summary>The packs "Print forms to sign" saves, each its own PDF as the GoEngage upload expects; the 201SF when
    /// the client has the 201SF tab.</summary>
    public static IReadOnlyList<PacketDefinition> SignaturePacks(bool stateReview) =>
        stateReview
            ? [PacketCatalog.IntakePackage, PacketCatalog.ApplicationPack, PacketCatalog.EligibilityReview]
            : [PacketCatalog.IntakePackage, PacketCatalog.ApplicationPack];

    /// <summary>Records that a PDF with forms to sign was saved (again): it's waiting for its signed copy.</summary>
    public static void Printed(IntakeRecord r, string fileName, IEnumerable<FormId> forms, int pages, StaffStamp by, DateTimeOffset at)
    {
        var signForms = forms.Where(NeedsSignature).Select(f => f.ToString()).ToList();
        if (signForms.Count == 0) return;
        r.Signatures.RemoveAll(s => Same(s.FileName, fileName));
        r.Signatures.Add(new SignatureRecord
        {
            FileName = fileName, Forms = forms.Select(f => f.ToString()).ToList(), Pages = pages, PrintedAt = at, PrintedBy = by.Name,
        });
    }

    /// <summary>The signed copy took this PDF's place.</summary>
    public static void Signed(IntakeRecord r, string fileName, int pages, StaffStamp by, DateTimeOffset at)
    {
        var s = Find(r, fileName) ?? throw new InvalidOperationException($"{fileName} isn't waiting for a signed copy.");
        s.SignedAt = at; s.SignedBy = by.Name; s.SignedPages = pages;
        r.Activity.Add(new Activity.ActivityEntry { At = at, By = by, Action = SignedAction, Changes = [new("Document", fileName, "signed copy")] });
    }

    public const string SignedAction = "Added a signed copy";

    public static SignatureRecord? Find(IntakeRecord r, string fileName) => r.Signatures.LastOrDefault(s => Same(s.FileName, fileName));

    /// <summary>PDFs (still among the client's files) waiting for their signed copy, oldest first.</summary>
    public static IReadOnlyList<SignatureRecord> Waiting(IntakeRecord r, IEnumerable<string> clientFiles)
    {
        var files = new HashSet<string>(clientFiles, StringComparer.OrdinalIgnoreCase);
        return r.Signatures.Where(s => s.SignedAt is null && files.Contains(s.FileName)).OrderBy(s => s.PrintedAt).ToList();
    }

    public static bool IsSigned(IntakeRecord r, string fileName) => Find(r, fileName) is { SignedAt: not null };

    public static bool IsWaiting(IntakeRecord r, string fileName) => Find(r, fileName) is { SignedAt: null };

    /// <summary>
    /// Null when the scan looks like the printed PDF; otherwise what to check. More pages is common (blank backs from
    /// double-sided scanning); fewer means a page is missing.
    /// </summary>
    public static string? PageCheck(int printed, int scanned) =>
        printed <= 0 || scanned == printed ? null
        : scanned < printed ? $"The scan has {scanned} page{(scanned == 1 ? "" : "s")} but {printed} were printed: is a page missing?"
        : $"The scan has {scanned} pages but {printed} were printed: blank backs from double-sided scanning, or another form in the stack?";

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
