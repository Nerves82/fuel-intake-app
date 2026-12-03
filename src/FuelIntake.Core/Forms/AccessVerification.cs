using FuelIntake.Core.Lists;
using FuelIntake.Core.Model;

namespace FuelIntake.Core.Forms;

/// <summary>
/// The ACCESS Verification form (3104(e)): what it prints comes from the Household, Client, Application and
/// Fuel &amp; Electric tabs; the ACCESS tab gathers those answers in the form's order. This lists what's still blank.
/// </summary>
public static class AccessVerification
{
    /// <summary>The form has rows for the head of household and three more members.</summary>
    public const int MembersOnForm = 4;

    /// <summary>
    /// What's still blank on the ACCESS form, in the form's order ("Member 2: SSN", "SNAP verified date"…).
    /// Hints only, not errors: a blank can be right (no vendor yet, no SNAP).
    /// </summary>
    public static IReadOnlyList<string> StillBlank(IntakeRecord r, IntakeCalculations c)
    {
        var blank = new List<string>();
        foreach (var m in c.Members.Take(MembersOnForm))
        {
            var d = m.Data;
            var who = m.Number == 1 ? "Head of household" : $"Member {m.Number}";
            var missing = new List<string>();
            if (!m.IsPresent) missing.Add("name");
            if (string.IsNullOrWhiteSpace(d.Ssn)) missing.Add("SSN");
            if (string.IsNullOrWhiteSpace(d.Disabled)) missing.Add("disabled (Y/N)");
            var hasIncome = IntakeCalculations.MemberIncomeTotal(d) is > 0 || IntakeCalculations.IncomeSources(d).Count > 0;
            if (hasIncome && d.IncomeVerifiedDate is null) missing.Add("income verified date");
            if (missing.Count > 0) blank.Add($"{who}: {string.Join(", ", missing)}");
        }

        var b = r.Client.Benefits;
        if (b.Snap && b.SnapAmount is null) blank.Add("SNAP amount");
        if (b.Snap && b.SnapVerifiedDate is null) blank.Add("SNAP verified date");

        var fe = r.FuelElectric;
        var sfa = r.Application.SeasonalFuelStatus;
        if (string.IsNullOrWhiteSpace(sfa)) blank.Add("Seasonal Fuel status");
        else if (sfa == ChoiceLists.SeasonalFuelStatus[0]) // Active
        {
            if (fe.SeasonalFuelAmountGranted is null) blank.Add("Seasonal Fuel amount granted");
            if (fe.SeasonalFuelDateGranted is null) blank.Add("Seasonal Fuel date granted");
        }

        if (string.IsNullOrWhiteSpace(fe.FuelType)) blank.Add("Fuel type");
        var vendor = !string.IsNullOrWhiteSpace(fe.Vendor);
        var electric = !string.IsNullOrWhiteSpace(fe.ElectricProvider);
        if (!vendor && !electric) blank.Add("Fuel vendor or electric provider");
        if (vendor && string.IsNullOrWhiteSpace(fe.VendorAccount)) blank.Add("Vendor account #");
        if (electric && string.IsNullOrWhiteSpace(fe.ElectricAccount)) blank.Add("Electric account #");
        return blank;
    }
}
