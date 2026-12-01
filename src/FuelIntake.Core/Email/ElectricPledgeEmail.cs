using System.Globalization;
using FuelIntake.Core.Formatting;
using FuelIntake.Core.Model;
using FuelIntake.Core.Packets;

namespace FuelIntake.Core.Email;

/// <summary>
/// The email that sends an Electric Pledge to the electric company (disconnect notices). Most companies take pledges
/// another way, but some need it emailed, so it's always offered. To from the vendor list (or the contact override on
/// tab 5), subject and message from Agency settings (with defaults), and the Electric Pledge PDF attached.
/// </summary>
public static class ElectricPledgeEmail
{
    public const string DefaultSubject = "Electric Pledge - {ClientName} - {ServiceAddress}";

    public const string DefaultBody =
        """
        Hello {Provider},

        Attached is an Electric Pledge from NEKCA Crisis Fuel for {ClientName} at {ServiceAddress}, {ServiceTown}.

        Account #: {Account}
        Amount pledged: {PledgeTotal}
        Disconnect date: {DisconnectDate}

        Thank you,
        {StaffName}
        {StaffPhone}
        """;

    /// <summary>The words staff can use in the subject and message, with what each becomes.</summary>
    public static readonly IReadOnlyList<(string Token, string Meaning)> Placeholders =
    [
        ("{ClientName}", "client's first and last name"),
        ("{First}", "client's first name"),
        ("{Last}", "client's last name"),
        ("{ServiceAddress}", "service address (street)"),
        ("{ServiceTown}", "service town, state and zip"),
        ("{ClientPhone}", "client's phone"),
        ("{Provider}", "electric company"),
        ("{Account}", "electric account #"),
        ("{AmountRequired}", "amount required to stop the disconnect"),
        ("{ReconnectionFee}", "reconnection fee"),
        ("{PledgeTotal}", "pledge total (amount + reconnection fee)"),
        ("{DisconnectDate}", "disconnect date"),
        ("{FundingSource}", "grant/funding source"),
        ("{PledgeDate}", "date the pledge was authorized"),
        ("{StaffName}", "staff name"),
        ("{StaffPhone}", "staff phone"),
        ("{StaffEmail}", "staff email"),
    ];

    /// <summary>File name pattern for the Electric Pledge PDF the email attaches.</summary>
    public const string PdfFileNamePattern = "{Initial}_{Last}_electric_pledge_{Date}";

    public static EmailDraft Build(IntakeRecord r, IntakeCalculations calc, AgencySettings settings)
    {
        var values = Values(r, calc);
        var subject = FuelOrderEmail.Fill(string.IsNullOrWhiteSpace(settings.PledgeEmailSubject) ? DefaultSubject : settings.PledgeEmailSubject, values);
        var body = FuelOrderEmail.FillBody(string.IsNullOrWhiteSpace(settings.PledgeEmailBody) ? DefaultBody : settings.PledgeEmailBody, values);
        return new EmailDraft(FuelOrderEmail.Addresses(calc.ElectricEmails), FuelOrderEmail.OneLine(subject), body);
    }

    /// <summary>Reasons the email can't be made yet (shown on the Review tab).</summary>
    public static IReadOnlyList<string> Problems(IntakeRecord r, IntakeCalculations calc)
    {
        var p = new List<string>();
        if (string.IsNullOrWhiteSpace(r.FuelElectric.ElectricProvider)) p.Add("Pick the electric provider on tab 5.");
        else if (FuelOrderEmail.Addresses(calc.ElectricEmails).Count == 0)
            p.Add("The electric company has no email on the vendor list. Add one there, or type it under \"Different contact for this pledge?\" on tab 5.");
        if (calc.PledgeTotal is null) p.Add("Enter the amount required on the Electric Pledge (tab 5).");
        return p;
    }

    public static string PdfFileName(IntakeRecord r, DateOnly today, string dateFormat = "MM_dd_yy") =>
        PacketCatalog.ExpandFileName(PdfFileNamePattern, r.Client.FirstName, r.Client.LastName, today, dateFormat) + ".pdf";

    /// <summary>The newest Electric Pledge PDF already in the client's folder, or null.</summary>
    public static string? FindSavedPdf(IEnumerable<string> fileNames, IntakeRecord r, string dateFormat = "MM_dd_yy") =>
        FuelOrderEmail.FindNewest(fileNames, r, "{Initial}_{Last}_electric_pledge_", dateFormat);

    private static Dictionary<string, string> Values(IntakeRecord r, IntakeCalculations calc)
    {
        var p = r.FuelElectric.ElectricPledge;
        static string D(DateOnly? d) => d?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture) ?? "";
        return new(StringComparer.OrdinalIgnoreCase)
        {
            ["ClientName"] = calc.ClientFullName,
            ["First"] = r.Client.FirstName?.Trim() ?? "",
            ["Last"] = r.Client.LastName?.Trim() ?? "",
            ["ServiceAddress"] = calc.ServiceAddressLine1,
            ["ServiceTown"] = calc.ServiceAddressLine2,
            ["ClientPhone"] = Phone.IsValid(r.Client.Phone) ? Phone.Format(r.Client.Phone) : r.Client.Phone?.Trim() ?? "",
            ["Provider"] = calc.ElectricVendor?.Name.Trim() ?? r.FuelElectric.ElectricProvider?.Trim() ?? "",
            ["Account"] = r.FuelElectric.ElectricAccount?.Trim() ?? "",
            ["AmountRequired"] = p.AmountRequired is null ? "" : Money.Format(p.AmountRequired),
            ["ReconnectionFee"] = p.ReconnectionFee is null ? "" : Money.Format(p.ReconnectionFee),
            ["PledgeTotal"] = calc.PledgeTotal is null ? "" : Money.Format(calc.PledgeTotal),
            ["DisconnectDate"] = D(p.DisconnectDate),
            ["FundingSource"] = p.FundingSource?.Trim() ?? "",
            ["PledgeDate"] = D(p.Date),
            ["StaffName"] = r.Staff.StaffName?.Trim() ?? "",
            ["StaffPhone"] = Phone.IsValid(calc.StaffPhone) ? Phone.Format(calc.StaffPhone) : calc.StaffPhone,
            ["StaffEmail"] = calc.StaffEmail,
        };
    }
}
