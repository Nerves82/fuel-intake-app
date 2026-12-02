using System.Globalization;
using FuelIntake.Core.Contacts;
using FuelIntake.Core.Formatting;
using FuelIntake.Core.Lists;
using FuelIntake.Core.Model;
using FuelIntake.Core.Packets;

namespace FuelIntake.Core.Email;

/// <summary>
/// The email that sends an Expedited Seasonal Fuel Request to the State of Vermont: To = the district office picked on
/// the client (Settings → State of Vermont contacts), subject and message from Settings (with defaults), and one PDF
/// attached: the state's cover form, with the 201SF behind it when the status is "201SF Attached".
/// The client's SSN is on the cover form only, never in the message.
/// </summary>
public static class ExpeditedSeasonalFuelEmail
{
    public const string DefaultSubject = "Expedited Seasonal Fuel Request - {ClientName}";

    public const string DefaultBody =
        """
        Hello,

        Attached is an Expedited Seasonal Fuel Request from {Cap} Crisis Fuel for {ClientName}.

        SF application status: {SfStatus}

        Thank you,
        {StaffName}
        {StaffPhone}
        """;

    public static readonly IReadOnlyList<(string Token, string Meaning)> Placeholders =
    [
        ("{ClientName}", "client's first and last name"),
        ("{First}", "client's first name"),
        ("{Last}", "client's last name"),
        ("{Office}", "the district office it goes to"),
        ("{SfStatus}", "SF application status"),
        ("{Cap}", "agency (CAP)"),
        ("{OfficeLocation}", "our office location"),
        ("{Date}", "today's date"),
        ("{StaffName}", "staff name"),
        ("{StaffPhone}", "staff phone"),
        ("{StaffEmail}", "staff email"),
    ];

    public const string PdfFileNamePattern = "{Initial}_{Last}_expedited_seasonal_fuel_{Date}";

    /// <summary>The forms in the attached PDF: the cover, then the 201SF when it's attached.</summary>
    public static IReadOnlyList<FormId> Forms(IntakeRecord r) =>
        r.Expedited.SfStatus == ChoiceLists.SfAttached
            ? [FormId.ExpeditedSeasonalFuel, FormId.EligibilityReview201SF]
            : [FormId.ExpeditedSeasonalFuel];

    public static EmailDraft Build(IntakeRecord r, IntakeCalculations calc, AgencySettings settings, DateOnly today)
    {
        var values = Values(r, calc, settings, today);
        var subject = FuelOrderEmail.Fill(string.IsNullOrWhiteSpace(settings.ExpeditedEmailSubject) ? DefaultSubject : settings.ExpeditedEmailSubject, values);
        var body = FuelOrderEmail.FillBody(string.IsNullOrWhiteSpace(settings.ExpeditedEmailBody) ? DefaultBody : settings.ExpeditedEmailBody, values);
        var office = StateContact.Find(settings.StateContacts, r.Expedited.DistrictOffice);
        return new EmailDraft(FuelOrderEmail.Addresses(office?.Emails), FuelOrderEmail.OneLine(subject), body);
    }

    /// <summary>Reasons the request can't be emailed yet (shown on the Review tab).</summary>
    public static IReadOnlyList<string> Problems(IntakeRecord r, AgencySettings settings)
    {
        var p = new List<string>();
        if (settings.StateContacts.Count == 0)
            p.Add("Add the district office's email under Settings → Agency settings → State of Vermont.");
        else if (StateContact.Find(settings.StateContacts, r.Expedited.DistrictOffice) is not { } office)
            p.Add("Pick the district office it goes to.");
        else if (FuelOrderEmail.Addresses(office.Emails).Count == 0)
            p.Add($"{office.Name} has no email address in Settings → Agency settings → State of Vermont.");
        if (string.IsNullOrWhiteSpace(r.Expedited.SfStatus)) p.Add("Pick the SF application status.");
        if (string.IsNullOrWhiteSpace(r.Client.LastName)) p.Add("The client needs a name.");
        return p;
    }

    public static string PdfFileName(IntakeRecord r, DateOnly today, string dateFormat = "MM_dd_yy") =>
        PacketCatalog.ExpandFileName(PdfFileNamePattern, r.Client.FirstName, r.Client.LastName, today, dateFormat) + ".pdf";

    public static string? FindSavedPdf(IEnumerable<string> fileNames, IntakeRecord r, string dateFormat = "MM_dd_yy") =>
        FuelOrderEmail.FindNewest(fileNames, r, "{Initial}_{Last}_expedited_seasonal_fuel_", dateFormat);

    private static Dictionary<string, string> Values(IntakeRecord r, IntakeCalculations calc, AgencySettings s, DateOnly today) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["ClientName"] = calc.ClientFullName,
            ["First"] = r.Client.FirstName?.Trim() ?? "",
            ["Last"] = r.Client.LastName?.Trim() ?? "",
            ["Office"] = r.Expedited.DistrictOffice?.Trim() ?? "",
            ["SfStatus"] = r.Expedited.SfStatus?.Trim() ?? "",
            ["Cap"] = s.CapName?.Trim() ?? "",
            ["OfficeLocation"] = s.OfficeLocation?.Trim() ?? "",
            ["Date"] = today.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
            ["StaffName"] = r.Staff.StaffName?.Trim() ?? "",
            ["StaffPhone"] = Phone.IsValid(calc.StaffPhone) ? Phone.Format(calc.StaffPhone) : calc.StaffPhone,
            ["StaffEmail"] = calc.StaffEmail,
        };
}
