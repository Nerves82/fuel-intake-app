namespace FuelIntake.Core.Compliance;

/// <summary>
/// Agency-wide compliance standards (e.g. "Warmth", "Crisis Fuel"), kept in compliance.json in the
/// shared "_Fuel Intake Settings" folder. Editing them in the app needs the passcode.
/// Phase 2: a SharePoint list with permissions instead of a passcode.
/// </summary>
public sealed class ComplianceSettings
{
    public List<ComplianceStandard> Standards { get; set; } = [];

    /// <summary>PBKDF2-SHA256 of the passcode, and its salt (base64). Null until a passcode is set.</summary>
    public string? PasscodeHash { get; set; }
    public string? PasscodeSalt { get; set; }

    /// <summary>The two standards NEKCA starts with; nothing is required until someone with the passcode sets it.</summary>
    public static ComplianceSettings Defaults() => new()
    {
        Standards =
        [
            new() { Name = "Warmth", Description = "Applications paid from Warmth funds" },
            CrisisFuel(),
            Vermont201SF(),
            ExpeditedSeasonalFuel(),
        ],
    };

    /// <summary>Crisis Fuel with the Vermont Crisis Fuel Assistance Rules (3100–3113) switched on.</summary>
    public static ComplianceStandard CrisisFuel()
    {
        var s = new ComplianceStandard { Name = "Crisis Fuel", Description = "Applications paid from Crisis Fuel funds (Vermont Crisis Fuel Assistance Rules 3100–3113)" };
        s.AddCrisisFuelRules();
        return s;
    }

    public const string Vermont201SFName = "Vermont Fuel Assistance (201SF)";

    /// <summary>
    /// Built in: what the state's 201SF Eligibility Review needs from the intake, so the printed form isn't missing
    /// answers the app could have filled in. Agencies whose settings were saved before it existed add it from Settings.
    /// </summary>
    public static ComplianceStandard Vermont201SF() => new()
    {
        Name = Vermont201SFName,
        Description = "Everything the Vermont Fuel Assistance Eligibility Review (DCF form 201SF) asks that the intake can fill in",
        ExtraTabs = [InputTabs.Vermont201SF],
        Required =
        [
            "client.firstName", "client.lastName", "client.dateOfBirth", "client.addressPhysical", "client.city", "client.zip",
            "client.phone", "client.housingType",
            "household[*].firstName", "household[*].lastName", "household[*].dateOfBirth", "household[*].ssn", "household[*].citizenship",
            "fuelElectric.fuelType", "fuelElectric.vendor", "fuelElectric.vendorAccount",
            "fuelElectric.electricProvider", "fuelElectric.electricAccount",
            "staff.staffName",
        ],
    };

    public const string ExpeditedSFName = "Expedited Seasonal Fuel";

    /// <summary>
    /// Built in: an expedited Seasonal Fuel request to the state. Everything the 201SF standard needs (the 201SF goes
    /// with it), the district office and SF status, and both state tabs. Agencies whose settings were saved before it
    /// existed add it from Settings.
    /// </summary>
    public static ComplianceStandard ExpeditedSeasonalFuel()
    {
        var s = Vermont201SF();
        s.Name = ExpeditedSFName;
        s.Description = "An Expedited Seasonal Fuel Request to the state: the state's cover form and the 201SF, emailed to the district office";
        s.ExtraTabs = [InputTabs.ExpeditedSF, InputTabs.Vermont201SF];
        s.Required.AddRange(["expedited.districtOffice", "expedited.sfStatus"]);
        return s;
    }

    /// <summary>True when a standard with the built-in expedited standard's name is already in the list.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasExpeditedSF => Standards.Any(x => string.Equals(x.Name.Trim(), ExpeditedSFName, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when a standard with the built-in 201SF standard's name is already in the list.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Has201SF => Standards.Any(x => string.Equals(x.Name.Trim(), Vermont201SFName, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One standard: which fields must be filled in for an application under it.</summary>
public sealed class ComplianceStandard
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    /// <summary>Grant/funding sources that put an application under this standard automatically.</summary>
    public List<string> GrantSources { get; set; } = [];

    /// <summary>Field keys (see <see cref="FieldCatalog"/>) that must be filled in.</summary>
    public List<string> Required { get; set; } = [];

    /// <summary>Rule tests that apply (ids from <see cref="ComplianceChecks"/>), e.g. Crisis Fuel's income limit.</summary>
    public List<string> Checks { get; set; } = [];

    /// <summary>Extra input tabs this standard adds to the intake (ids from <see cref="InputTabs"/>).</summary>
    public List<string> ExtraTabs { get; set; } = [];

    /// <summary>Adds the Crisis Fuel rules (3100–3113): their checks and the fields rule 3104 requires. Keeps what's there.</summary>
    public void AddCrisisFuelRules()
    {
        foreach (var k in ComplianceChecks.CrisisFuelRequired) if (!Required.Contains(k)) Required.Add(k);
        foreach (var k in ComplianceChecks.CrisisFuel) if (!Checks.Contains(k)) Checks.Add(k);
    }

    /// <summary>True when any Crisis Fuel rule check is switched on: the intake then shows the Crisis Fuel rule help.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesCrisisFuelRules => Checks.Any(ComplianceChecks.CrisisFuel.Contains);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasAllCrisisFuelRules =>
        ComplianceChecks.CrisisFuel.All(Checks.Contains) && ComplianceChecks.CrisisFuelRequired.All(Required.Contains);
}
