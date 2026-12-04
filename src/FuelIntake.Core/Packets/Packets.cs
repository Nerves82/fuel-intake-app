using System.Globalization;
using FuelIntake.Core.Lists;

namespace FuelIntake.Core.Packets;

/// <summary>The printable forms, in packet (workbook tab) order.</summary>
/// <remarks>Saved by name (never by number), so new forms can go in packet order.</remarks>
public enum FormId
{
    CoverSheet, GoEngageData, IntakePage1, IntakePage2, Application, Access, IncomeExpense,
    // the four consent forms signed with every application (cover sheet checklist #6–9)
    NekcaConsent, PartnersRelease, ThreeSquaresRelease, StatementOfUnderstanding,
    FuelOrder, ElectricPledge, ExpeditedSeasonalFuel, EligibilityReview201SF,
}

/// <summary>A ready-made packet from the Print Packets screen.</summary>
/// <param name="Name">Shown in the picker.</param>
/// <param name="FileNamePattern">Codes: {Initial} {Last} {First} {Date}.</param>
/// <param name="Forms">Forms always included.</param>
/// <param name="AddsFuelOrderOrPledge">Adds the Fuel Order, or the Electric Pledge for a disconnect notice.</param>
/// <param name="StaffOnly">Contains SSNs and income: never upload to GoEngage.</param>
/// <param name="AddsStateReview">Adds the state's 201SF when the client has the 201SF tab (a blank pack always has it).</param>
public sealed record PacketDefinition(string Name, string FileNamePattern, IReadOnlyList<FormId> Forms,
    bool AddsFuelOrderOrPledge = false, bool StaffOnly = false, bool AddsStateReview = false);

public static class PacketCatalog
{
    public static readonly IReadOnlyList<FormId> AllForms = Enum.GetValues<FormId>();

    public static readonly PacketDefinition CoverAndGoEngage = new(
        "Cover Sheet + GoEngage Data (staff only - do not upload)", "{Initial}_{Last}_cover_sheet_{Date}",
        [FormId.CoverSheet, FormId.GoEngageData], StaffOnly: true);

    public static readonly PacketDefinition IntakePackage = new(
        "Intake Form Package", "{Initial}_{Last}_signed_intake_{Date}", [FormId.IntakePage1, FormId.IntakePage2]);

    public static readonly PacketDefinition ApplicationPack = new(
        "Application Forms Pack", "{Initial}_{Last}_fuel_assistance_{Date}",
        [FormId.Application, FormId.Access, FormId.IncomeExpense], AddsFuelOrderOrPledge: true);

    /// <summary>The state's DCF form 201SF, filled from the intake (staff and client complete the rest).</summary>
    public static readonly PacketDefinition EligibilityReview = new(
        "Vermont Fuel Assistance Eligibility Review (201SF)", "{Initial}_{Last}_201SF_{Date}", [FormId.EligibilityReview201SF]);

    /// <summary>The state's Expedited Seasonal Fuel Request cover form with the 201SF behind it.</summary>
    public static readonly PacketDefinition ExpeditedSeasonalFuel = new(
        "Expedited Seasonal Fuel Request (state cover + 201SF)", "{Initial}_{Last}_expedited_seasonal_fuel_{Date}",
        [FormId.ExpeditedSeasonalFuel, FormId.EligibilityReview201SF]);

    /// <summary>Only the forms the client signs (<see cref="Signing.ClientSigns"/>), to print for the signing visit.</summary>
    public static readonly PacketDefinition FormsToSign = new(
        "Forms the client signs", "{Initial}_{Last}_forms_to_sign_{Date}",
        AllForms.Where(f => Signing.ClientSigns(f) && f != FormId.EligibilityReview201SF).ToList(), AddsStateReview: true);

    /// <summary>The four consent forms signed with every application.</summary>
    public static readonly PacketDefinition ConsentForms = new(
        "Consent forms (NEKCA, Community Partners, 3SquaresVT, Statement of Understanding)", "{Initial}_{Last}_consent_forms_{Date}",
        [FormId.NekcaConsent, FormId.PartnersRelease, FormId.ThreeSquaresRelease, FormId.StatementOfUnderstanding]);

    public static readonly PacketDefinition All = new("All forms", "{Initial}_{Last}_all_forms_{Date}", AllForms, StaffOnly: true);

    public static readonly IReadOnlyList<PacketDefinition> Packs = [CoverAndGoEngage, IntakePackage, ApplicationPack, EligibilityReview, ExpeditedSeasonalFuel, ConsentForms, FormsToSign, All];

    /// <summary>File name pattern for a custom selection.</summary>
    public const string CustomFileNamePattern = "{Initial}_{Last}_forms_{Date}";

    /// <summary>A custom selection with a staff-only form in it, named so it's never copied for upload to GoEngage.</summary>
    public const string CustomStaffOnlyFileNamePattern = "{Initial}_{Last}_staff_only_forms_{Date}";

    /// <summary>
    /// The file name pattern for a custom selection of these forms: one form is named after it
    /// ("{Initial}_{Last}_fuel_order_{Date}"), several are "forms" (or "staff_only_forms" with a staff-only one).
    /// </summary>
    public static string CustomPattern(IEnumerable<FormId> forms)
    {
        var list = forms.Distinct().ToList();
        if (list.Count == 1) return SingleFormPattern(list[0]);
        return list.Any(IsStaffOnly) ? CustomStaffOnlyFileNamePattern : CustomFileNamePattern;
    }

    /// <summary>
    /// A form's name in file names. Staff-only ones keep "cover_sheet" / "goengage_data", which the GoEngage upload
    /// always keeps back; the others hold the words the upload packs look for ("fuel_order", "access", "income"…).
    /// </summary>
    public static string FileSlug(FormId f) => f switch
    {
        FormId.CoverSheet => "cover_sheet",
        FormId.GoEngageData => "goengage_data",
        FormId.IntakePage1 => "intake_page_1",
        FormId.IntakePage2 => "intake_page_2",
        FormId.Application => "application",
        FormId.Access => "access_verification",
        FormId.IncomeExpense => "income_expense",
        FormId.NekcaConsent => "nekca_consent",
        FormId.PartnersRelease => "community_partners_release",
        FormId.ThreeSquaresRelease => "3squaresvt_release",
        FormId.StatementOfUnderstanding => "statement_of_understanding",
        FormId.FuelOrder => "fuel_order",
        FormId.ElectricPledge => "electric_pledge",
        FormId.ExpeditedSeasonalFuel => "expedited_sf_request",
        FormId.EligibilityReview201SF => "201SF",
        _ => f.ToString().ToLowerInvariant(),
    };

    /// <summary>The file name pattern for a PDF of just this form.</summary>
    public static string SingleFormPattern(FormId f) => $"{{Initial}}_{{Last}}_{FileSlug(f)}_{{Date}}";

    /// <summary>Every name the Print tab makes by itself (packs, custom selections, single forms): while the file name
    /// is still one of these, changing the selection renames it; a name staff typed is left alone.</summary>
    public static IEnumerable<string> AutoNamePatterns =>
        Packs.Select(p => p.FileNamePattern).Append(CustomFileNamePattern).Append(CustomStaffOnlyFileNamePattern)
             .Concat(AllForms.Select(SingleFormPattern));

    /// <summary>Name shown in the form picker.</summary>
    public static string Title(FormId f) => f switch
    {
        FormId.CoverSheet => "Cover Sheet",
        FormId.GoEngageData => "GoEngage Data",
        FormId.IntakePage1 => "Intake page 1",
        FormId.IntakePage2 => "Intake page 2",
        FormId.Application => "Application",
        FormId.Access => "ACCESS Verification",
        FormId.IncomeExpense => "Income/Expense Worksheet",
        FormId.NekcaConsent => "NEKCA Consent for Release",
        FormId.PartnersRelease => "Community Partners Release",
        FormId.ThreeSquaresRelease => "ESD Release to 3SquaresVT",
        FormId.StatementOfUnderstanding => "Statement of Understanding (204NST)",
        FormId.FuelOrder => "Fuel Order",
        FormId.ElectricPledge => "Electric Pledge",
        FormId.EligibilityReview201SF => "201SF Eligibility Review (state form)",
        FormId.ExpeditedSeasonalFuel => "Expedited Seasonal Fuel Request (state cover)",
        _ => f.ToString(),
    };

    /// <summary>Staff-only forms (SSNs and income).</summary>
    public static bool IsStaffOnly(FormId f) => f is FormId.CoverSheet or FormId.GoEngageData;

    /// <summary>The forms a packet prints for this crisis type, in packet order.</summary>
    /// <param name="stateReview">The client has the 201SF tab (or it's blank paperwork): packs that add the 201SF do.</param>
    public static IReadOnlyList<FormId> FormsFor(PacketDefinition pack, string? crisisType, bool stateReview = false)
    {
        var forms = new List<FormId>(pack.Forms);
        if (pack.AddsFuelOrderOrPledge)
            forms.Add(crisisType?.Trim() == CrisisTypes.DisconnectNotice ? FormId.ElectricPledge : FormId.FuelOrder);
        if (pack.AddsStateReview && stateReview) forms.Add(FormId.EligibilityReview201SF);
        return forms.Distinct().OrderBy(f => (int)f).ToList();
    }

    /// <summary>
    /// A file name to copy by hand, for blank paperwork: "F_Last_signed_intake_mm_dd_yy" (the codes as words, the date
    /// as its format).
    /// </summary>
    public static string FileNameGuide(string pattern, string dateFormat = "MM_dd_yy") => pattern
        .Replace("{Initial}", "F").Replace("{First}", "First").Replace("{Last}", "Last")
        .Replace("{Date}", dateFormat.ToLowerInvariant());

    /// <summary>Fills {Initial} {Last} {First} {Date} and removes characters Windows doesn't allow in file names.</summary>
    public static string ExpandFileName(string pattern, string? first, string? last, DateOnly date, string dateFormat = "MM_dd_yy")
    {
        first = first?.Trim() ?? ""; last = last?.Trim() ?? "";
        var name = pattern
            .Replace("{Initial}", first.Length > 0 ? first[..1] : "")
            .Replace("{First}", first)
            .Replace("{Last}", last)
            .Replace("{Date}", date.ToString(dateFormat, CultureInfo.InvariantCulture));
        return Storage.ClientFolders.SafeName(name);
    }
}
