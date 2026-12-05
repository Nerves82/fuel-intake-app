using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FuelIntake.Core.Model;

namespace FuelIntake.Core.Storage;

/// <summary>
/// Turns a real client's intake record into a made-up one for the DEV database (Steve, Dec 2026: "pull some PROD data
/// over into DEV for testing"). It works from an <b>allow list</b>: only answers listed in <see cref="Kept"/> (choices,
/// amounts, program dates, the agency's own staff and vendors) are copied as they are; names, SSNs, phones, emails,
/// addresses and birth dates are replaced with obviously fake ones (<see cref="Faked"/>); every other text answer is
/// left out. A field added to the form later is therefore left out until someone decides it is safe to keep.
/// Notes, the change history and signature and printout records are never copied (they can quote anything or name files).
/// The same <paramref name="seed"/> gives the same fake person, so running the copy again finds the earlier copy.
/// </summary>
public static class Deidentify
{
    /// <summary>Text answers copied as they are: choices, quantities, program dates, staff and vendor details. Paths are intake.json's.</summary>
    public static readonly IReadOnlySet<string> Kept = new HashSet<string>(StringComparer.Ordinal)
    {
        // the agency's own staff (not client data)
        "createdBy.name", "createdBy.email", "staff.appDate", "staff.staffName", "staff.initialsOverride", "staff.phoneOverride",
        "staff.emailOverride", "staff.staffSnapshot.name", "staff.staffSnapshot.initials", "staff.staffSnapshot.phone", "staff.staffSnapshot.email",
        "createdAt",
        // where and how they live: town level only
        "client.city", "client.state", "client.zip", "client.county", "client.schoolDistrict", "client.primaryLanguage",
        "client.englishFluency", "client.translatorNeeded", "client.housingType", "client.householdType",
        "client.benefits.snapPeriod", "client.benefits.snapVerifiedDate",
        // household: everything but names, birth dates, SSNs, immigration ids and typed-in descriptions
        "household[].gender", "household[].disabled", "household[].education", "household[].race", "household[].hispanic",
        "household[].citizenship", "household[].relationship", "household[].healthInsurance", "household[].incomeSource",
        "household[].moreIncomes[].source", "household[].militaryStatus", "household[].incomeVerifiedDate",
        // the application
        "application.complianceStandard", "application.status", "application.crisisType", "application.currentQuantity",
        "application.electricComponent", "application.landlordVerification", "application.seasonalFuelStatus",
        "application.determination.warmthDate", "application.determination.vliteDate", "application.determination.crisisEligibleDate",
        "incomeExpenses.incomeChangeNextMonth",
        // fuel and electric: vendors are businesses; account numbers are faked below
        "fuelElectric.seasonalFuelDateGranted", "fuelElectric.fuelType", "fuelElectric.vendor", "fuelElectric.electricProvider",
        "fuelElectric.fuelOrder.date", "fuelElectric.fuelOrder.tankSize", "fuelElectric.fuelOrder.fuelRemaining", "fuelElectric.fuelOrder.fuelLasts",
        "fuelElectric.fuelOrder.gallons", "fuelElectric.fuelOrder.estimatedDelivery", "fuelElectric.fuelOrder.fundingSource",
        "fuelElectric.invoice.gallons", "fuelElectric.invoice.deliveryDate", "fuelElectric.invoice.fundingSource",
        "fuelElectric.electricPledge.date", "fuelElectric.electricPledge.discountProgram", "fuelElectric.electricPledge.disconnectDate",
        "fuelElectric.electricPledge.fundingSource", "fuelElectric.electricPledge.nextBillDue",
        // the state's 201SF: choices only
        "stateReview.rentsRoom", "stateReview.caregiver", "stateReview.student", "stateReview.livingSituation", "stateReview.heatPayment",
        "stateReview.housingKind", "stateReview.bedrooms", "stateReview.rentBasedOnIncome", "stateReview.rentProgram", "stateReview.selfEmployment",
        "stateReview.job1.howOften", "stateReview.job1.pay[].datePaid", "stateReview.job1.pay[].hours",
        "stateReview.job2.howOften", "stateReview.job2.pay[].datePaid", "stateReview.job2.pay[].hours",
        "expedited.districtOffice", "expedited.sfStatus",
    };

    /// <summary>Text answers replaced with made-up values (only when the real record has one).</summary>
    public static readonly IReadOnlySet<string> Faked = new HashSet<string>(StringComparer.Ordinal)
    {
        "client.firstName", "client.lastName", "client.dateOfBirth", "client.addressPhysical", "client.addressMailing",
        "client.serviceAddressLine1", "client.phone", "client.email",
        "household[].firstName", "household[].lastName", "household[].dateOfBirth", "household[].ssn",
        "staff.caseNumber", "application.circumstance", "fuelElectric.vendorAccount", "fuelElectric.electricAccount",
        "stateReview.dayPhone", "stateReview.supplierAccountName", "stateReview.electricAccountName",
        "stateReview.job1.firstName", "stateReview.job1.initial", "stateReview.job1.employer", "stateReview.job1.employerPhone",
        "stateReview.job2.firstName", "stateReview.job2.initial", "stateReview.job2.employer", "stateReview.job2.employerPhone",
    };

    private static readonly string[] FirstNames =
    [
        "Testy", "Sunny", "Pat", "Robin", "Casey", "Jordan", "Morgan", "Riley", "Quinn", "Avery", "Rowan", "Sage", "Jamie", "Alex",
        "Taylor", "Drew", "Skyler", "Emerson", "Hayden", "Kendall", "Finley", "Dakota", "Reese", "Blair",
    ];

    private static readonly string[] LastNames =
    [
        "Fakename", "Testperson", "Madeupson", "Pretendly", "Notreal", "Samplesen", "Dummyfield", "Placeholder", "Mockridge",
        "Imaginary", "Fictional", "Exampleton", "Testwell", "Sandboxer", "Practiceman", "Trialsworth",
    ];

    private static readonly string[] Streets = ["Pretend Rd", "Test St", "Madeup Ln", "Sample Ave", "Fake Hill Rd", "Example Way"];

    /// <summary>A made-up copy of <paramref name="real"/>, marked as test data. <paramref name="real"/> isn't changed.</summary>
    public static IntakeRecord Copy(IntakeRecord real, int seed)
    {
        var root = JsonNode.Parse(IntakeJson.Serialize(real))!.AsObject();
        root["activity"] = new JsonArray();
        root["notes"] = new JsonArray();
        root["signatures"] = new JsonArray();
        root["formPrintouts"] = new JsonArray();
        root["signedForms"] = new JsonArray();
        var faker = new Faker(seed, real);
        Walk(root, "", faker);
        var copy = IntakeJson.Deserialize(root.ToJsonString());
        copy.IsTestData = true;
        return copy;
    }

    /// <summary>"_TEST Fakename, Testy" for the copy: test clients' folder names start "_TEST ".</summary>
    public static string FolderName(IntakeRecord copy, int seed) =>
        $"{ClientFolders.TestPrefix}{copy.Client.LastName ?? "Fakename"}, {copy.Client.FirstName ?? "Testy"} {(uint)seed % 10000:0000}";

    private static void Walk(JsonNode node, string path, Faker faker)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, child) in o.ToList())
                {
                    var p = path.Length == 0 ? key : $"{path}.{key}";
                    if (child is null) continue;
                    if (child is JsonValue v)
                    {
                        if (v.GetValueKind() != JsonValueKind.String) continue; // numbers and yes/no answers: amounts, counts, ticks
                        if (Kept.Contains(p)) continue;
                        var fake = Faked.Contains(p) ? faker.For(p, v.GetValue<string>()) : null;
                        if (fake is null) o.Remove(key); else o[key] = fake;
                    }
                    else Walk(child, p, faker);
                }
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    if (a[i] is JsonValue v)
                    {
                        if (v.GetValueKind() == JsonValueKind.String && !Kept.Contains(path + "[]")) a[i] = null;
                    }
                    else if (a[i] is { } child) Walk(child, path + "[]", faker);
                }
                if (a.Any(x => x is null))
                {
                    var keep = a.Where(x => x is not null).Select(x => x!.DeepClone()).ToList();
                    a.Clear();
                    foreach (var k in keep) a.Add(k);
                }
                break;
        }
    }

    /// <summary>Makes the fake values, the same fake for the same real value (so the client and household member 1 match).</summary>
    private sealed class Faker(int seed, IntakeRecord real)
    {
        private readonly Random random = new(seed);
        private readonly Dictionary<string, string> firsts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> lasts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> same = new(StringComparer.Ordinal);

        private string First(string real) => Map(firsts, real, () => FirstNames[random.Next(FirstNames.Length)]);
        private string Last(string real) => Map(lasts, real, () => LastNames[random.Next(LastNames.Length)]);

        private static string Map(Dictionary<string, string> map, string key, Func<string> make)
        {
            key = key.Trim();
            if (!map.TryGetValue(key, out var v)) map[key] = v = make();
            return v;
        }

        private string Once(string key, Func<string> make) => Map(same, key, make);

        private string Phone() => Once("phone", () => $"802-555-01{random.Next(100):00}");
        private string Street() => Once("street", () => $"{random.Next(1, 999)} {Streets[random.Next(Streets.Length)]}");
        private string FullName() => $"{First(real.Client.FirstName ?? "")} {Last(real.Client.LastName ?? "")}".Trim();

        public string? For(string path, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            return path switch
            {
                "client.firstName" or "household[].firstName" or "stateReview.job1.firstName" or "stateReview.job2.firstName" => First(value),
                "client.lastName" or "household[].lastName" => Last(value),
                "stateReview.job1.initial" or "stateReview.job2.initial" => "T",
                "client.dateOfBirth" or "household[].dateOfBirth" => ShiftedDate(value),
                "household[].ssn" => $"000-{random.Next(10, 100)}-{random.Next(1000, 10000)}",
                "client.addressPhysical" or "client.addressMailing" or "client.serviceAddressLine1" => Street(),
                "client.phone" or "stateReview.dayPhone" => Phone(),
                "stateReview.job1.employerPhone" or "stateReview.job2.employerPhone" => $"802-555-01{random.Next(100):00}",
                "client.email" => Once("email", () => $"test{random.Next(1000, 10000)}@example.com"),
                "staff.caseNumber" => Once("case", () => $"T{random.Next(10000, 100000)}"),
                "fuelElectric.vendorAccount" or "fuelElectric.electricAccount" => $"TEST-{random.Next(100000, 1000000)}",
                "stateReview.supplierAccountName" or "stateReview.electricAccountName" => FullName(),
                "stateReview.job1.employer" or "stateReview.job2.employer" => "Pretend Employer",
                // typed in by staff, so it can name anyone: a stand-in keeps the answer filled
                "application.circumstance" => "Made-up circumstance for testing (the real one isn't copied).",
                _ => null,
            };
        }

        /// <summary>The real date moved by up to half a year, so ages (seniors, children) stay about the same.</summary>
        private string? ShiftedDate(string value) =>
            DateOnly.TryParse(value, CultureInfo.InvariantCulture, out var d)
                ? d.AddDays(random.Next(-180, 181)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : null;
    }
}
