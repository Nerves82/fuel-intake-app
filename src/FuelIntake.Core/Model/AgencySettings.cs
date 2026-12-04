using FuelIntake.Core.Eligibility;

namespace FuelIntake.Core.Model;

/// <summary>Agency-wide settings (the workbook's Settings tab). Edited by staff, not per client.</summary>
public sealed class AgencySettings
{
    public PovertyGuidelines PovertyGuidelines { get; set; } = PovertyGuidelines.Hhs2026;

    /// <summary>Crisis Fuel income limit as a fraction of FPL: 2.0 = under 200%.</summary>
    public decimal IncomeLimit { get; set; } = 2.0m;

    /// <summary>Fuel Order "send invoice to" email when the staff member has none.</summary>
    public string? DefaultInvoiceEmail { get; set; }

    /// <summary>Fuel Order "send invoice to" phone when the staff member has none.</summary>
    public string? DefaultInvoicePhone { get; set; }

    /// <summary>Subject of the Fuel Order email to the vendor; blank = the built-in default (Email.FuelOrderEmail).</summary>
    public string? FuelOrderEmailSubject { get; set; }

    /// <summary>Message of the Fuel Order email; blank = the built-in default.</summary>
    public string? FuelOrderEmailBody { get; set; }

    /// <summary>Subject of the Electric Pledge email to the electric company; blank = the built-in default (Email.ElectricPledgeEmail).</summary>
    public string? PledgeEmailSubject { get; set; }

    /// <summary>Message of the Electric Pledge email; blank = the built-in default.</summary>
    public string? PledgeEmailBody { get; set; }

    /// <summary>The agency on state forms ("CAP:" on the Expedited Seasonal Fuel Request).</summary>
    public string? CapName { get; set; } = "NEKCA";

    /// <summary>The Crisis Fuel office ("Office Location:" on state forms), e.g. St. Johnsbury.</summary>
    public string? OfficeLocation { get; set; }

    /// <summary>The office fax number for state forms.</summary>
    public string? OfficeFax { get; set; }

    /// <summary>
    /// State of Vermont contacts staff email from the app (e.g. each Economic Services District Office), with their
    /// email addresses. The Expedited Seasonal Fuel Request goes to the one picked on the client.
    /// </summary>
    public List<Contacts.StateContact> StateContacts { get; set; } = [];

    /// <summary>Subject of the Expedited Seasonal Fuel Request email; blank = the built-in default (Email.ExpeditedSeasonalFuelEmail).</summary>
    public string? ExpeditedEmailSubject { get; set; }

    /// <summary>Message of the Expedited Seasonal Fuel Request email; blank = the built-in default.</summary>
    public string? ExpeditedEmailBody { get; set; }

    /// <summary>
    /// How Prepare for upload groups and names the PDFs for GoEngage (the supervisor's packets). Empty: the client's
    /// PDFs are copied one by one, as they are.
    /// </summary>
    public List<Uploads.UploadPack> UploadPacks { get; set; } = Uploads.UploadPacks.Nekca();

    /// <summary>The statuses staff pick for an application (Settings → Statuses), in order.</summary>
    public List<string> Statuses { get; set; } = Status.ApplicationStatuses.Defaults();

    /// <summary>
    /// The Fuel Team Vendor List in Microsoft Lists (Settings → Vendors): when it's on, saving the vendor list in the app
    /// also adds, changes and deletes the List's rows.
    /// </summary>
    public MicrosoftLists.VendorListSettings VendorList { get; set; } = new();

    /// <summary>A copy to change and save (the lists inside are shared, so replace them rather than editing in place).</summary>
    public AgencySettings Copy() => (AgencySettings)MemberwiseClone();

    /// <summary>Grant/funding sources offered on the Fuel Order, invoice and Electric Pledge.</summary>
    public List<GrantSource> GrantSources { get; set; } = [];

    /// <summary>Client folders live under Documents\&lt;this&gt; in phase 1.</summary>
    public string ClientsRootFolderName { get; set; } = "Client Files - Fuel 26-27";

    /// <summary>Between last and first name in client folder names: "Smith, Jane".</summary>
    public string FolderNameSeparator { get; set; } = ", ";

    /// <summary>Date format used in file names, e.g. 11_20_26.</summary>
    public string FileDateFormat { get; set; } = "MM_dd_yy";

    /// <summary>
    /// Template folder, relative to the user's profile folder (phase 1). Forms the app doesn't draw
    /// itself (the consent forms) are copied from here into each new client folder.
    /// </summary>
    public string TemplateFolder { get; set; } =
        @"Northeast Kingdom Community Action, Inc\3025 Crisis Fuel (07 31) - General\Navigator\Masters\Fuel Assistance - Applications and Forms";

    /// <summary>Template files copied into each new client folder (exact names).</summary>
    public List<string> TemplateFiles { get; set; } = ["FA (pg. 2.3-2.6) - Consent Forms.pdf"];
}
