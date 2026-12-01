using FuelIntake.Core.Contacts;
using FuelIntake.Core.Email;
using FuelIntake.Core.Model;

namespace FuelIntake.Core.Tests;

public class ElectricPledgeEmailTests
{
    private static (IntakeRecord R, IntakeCalculations C) Pledge(string? emails = "Pledges <pledges@example.com>")
    {
        var r = FuelIntake.Core.TestData.SampleIntakes.SingleSenior("Testy", "Sampleton", FakeIntake.Today);
        r.Application.CrisisType = FuelIntake.Core.Lists.CrisisTypes.DisconnectNotice;
        r.FuelElectric.ElectricProvider = "Example Power - St. Johnsbury";
        r.FuelElectric.ElectricAccount = "TEST-77";
        r.FuelElectric.ElectricPledge.AmountRequired = 312.40m;
        r.FuelElectric.ElectricPledge.ReconnectionFee = 25m;
        r.FuelElectric.ElectricPledge.DisconnectDate = new DateOnly(2026, 12, 8);
        var ctx = FakeIntake.Context() with
        {
            Vendors = new VendorDirectory([new Vendor("Example Power", "St. Johnsbury", emails)]),
            Settings = new AgencySettings(),
        };
        return (r, new IntakeCalculations(r, ctx));
    }

    [Fact]
    public void Build_SendsThePledgeToTheElectricCompany()
    {
        var (r, c) = Pledge();
        var mail = ElectricPledgeEmail.Build(r, c, new AgencySettings());
        Assert.Equal("pledges@example.com", Assert.Single(mail.To));
        Assert.Equal("Electric Pledge - Testy Sampleton - 12 Pretend Pond Rd", mail.Subject);
        Assert.StartsWith("Hello Example Power,", mail.Body);
        Assert.Contains("Account #: TEST-77", mail.Body);
        Assert.Contains("Amount pledged: $337.40", mail.Body);
        Assert.Contains("Disconnect date: 12/08/2026", mail.Body);
        Assert.DoesNotContain("{", mail.Body);
        Assert.Empty(ElectricPledgeEmail.Problems(r, c));
    }

    [Fact]
    public void NoEmailOnTheList_SaysWhereToTypeOne_AndTheOverrideWorks()
    {
        var (r, c) = Pledge(emails: null);
        Assert.Contains(ElectricPledgeEmail.Problems(r, c), p => p.Contains("Different contact for this pledge?"));
        r.FuelElectric.ElectricEmailOverride = "someone@example.org";
        Assert.Empty(ElectricPledgeEmail.Problems(r, c));
        Assert.Equal("someone@example.org", Assert.Single(ElectricPledgeEmail.Build(r, c, new AgencySettings()).To));
    }

    [Fact]
    public void AgencyWording_AndSavedPdf()
    {
        var (r, c) = Pledge();
        var mail = ElectricPledgeEmail.Build(r, c, new AgencySettings { PledgeEmailSubject = "Pledge {Account}", PledgeEmailBody = "Total {PledgeTotal}" });
        Assert.Equal("Pledge TEST-77", mail.Subject);
        Assert.Equal("Total $337.40", mail.Body);
        Assert.Equal("T_Sampleton_electric_pledge_11_23_26.pdf", ElectricPledgeEmail.PdfFileName(r, new DateOnly(2026, 11, 23)));
        Assert.Equal("T_Sampleton_electric_pledge_11_30_26.pdf", ElectricPledgeEmail.FindSavedPdf(
            ["T_Sampleton_fuel_order_12_01_26.pdf", "T_Sampleton_electric_pledge_11_23_26.pdf", "T_Sampleton_electric_pledge_11_30_26.pdf"], r));
    }
}
