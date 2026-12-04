using FuelIntake.Core.Model;
using FuelIntake.Core.Packets;

namespace FuelIntake.Core.Tests;

public class FormSheetsTests
{
    private static readonly StaffStamp Pat = new("Pat Example", "pat.example@example.org");
    private static readonly DateTimeOffset At = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    private static FormSheet Sheet(IntakeRecord r, FormId f, IEnumerable<string> files, Func<FormId, string?>? now = null) =>
        FormSheets.Build(r, [f], files, now).Single();

    [Fact]
    public void Statuses_FollowPrintingAndSigning()
    {
        var r = new IntakeRecord { IsTestData = true };
        Assert.Equal(SheetStatus.NoSignature, Sheet(r, FormId.FuelOrder, []).Status);
        Assert.Equal(SheetStatus.NeedsSignature, Sheet(r, FormId.Application, []).Status);

        FormSheets.Printed(r, [(FormId.Application, 2, "aaa"), (FormId.FuelOrder, 1, "x")], 77, Pat, At);
        Assert.Equal(SheetStatus.Waiting, Sheet(r, FormId.Application, []).Status);
        Assert.Empty(r.FormPrintouts.Where(p => p.Form == "FuelOrder")); // nobody signs it: not recorded

        FormSheets.Signed(r, FormId.Application, "T_Sampleton_application_signed_12_04_26.pdf", 2, "aaa", "scan.pdf", Pat, At.AddHours(1));
        var signed = Sheet(r, FormId.Application, ["T_Sampleton_application_signed_12_04_26.pdf"], _ => "aaa");
        Assert.Equal(SheetStatus.Signed, signed.Status);
        Assert.Equal([0, 1], signed.Signed!.Pages);
        Assert.False(signed.Changed);
        // the answers changed since: flagged
        Assert.True(Sheet(r, FormId.Application, ["T_Sampleton_application_signed_12_04_26.pdf"], _ => "bbb").Changed);
        // its file was deleted: back to waiting
        Assert.Equal(SheetStatus.Waiting, Sheet(r, FormId.Application, []).Status);
        // printed again to re-sign: waiting, with the old signed copy still known
        FormSheets.Printed(r, [(FormId.Application, 2, "bbb")], 78, Pat, At.AddHours(2));
        Assert.Equal(SheetStatus.Waiting, Sheet(r, FormId.Application, ["T_Sampleton_application_signed_12_04_26.pdf"]).Status);
    }

    [Fact]
    public void OlderSignedPackets_StillCount()
    {
        var r = new IntakeRecord { IsTestData = true };
        Signing.Printed(r, "T_Sampleton_fuel_assistance_12_04_26.pdf", [FormId.Application, FormId.Access, FormId.IncomeExpense], 4, Pat, At, 5,
            [new PageRef(FormId.Application, 1), new PageRef(FormId.Access, 1), new PageRef(FormId.IncomeExpense, 1), new PageRef(FormId.IncomeExpense, 2)]);
        Signing.Signed(r, "T_Sampleton_fuel_assistance_12_04_26.pdf", 4, Pat, At.AddHours(1));
        var s = Sheet(r, FormId.IncomeExpense, ["T_Sampleton_fuel_assistance_12_04_26.pdf"]);
        Assert.Equal(SheetStatus.Signed, s.Status);
        Assert.Equal("T_Sampleton_fuel_assistance_12_04_26.pdf", s.Signed!.FileName);
        Assert.Equal([2, 3], s.Signed.Pages);
    }

    [Fact]
    public void AMixedScan_IsSplitByForm()
    {
        var r = new IntakeRecord { IsTestData = true };
        FormSheets.Printed(r, [(FormId.Application, 2, null), (FormId.NekcaConsent, 1, null), (FormId.EligibilityReview201SF, 3, null)], 300, Pat, At);
        var scan = new List<ScannedPage>
        {
            new(0, new PageCode(FormId.NekcaConsent, 1, 300), false),
            new(1, null, true),                                           // blank back
            new(2, new PageCode(FormId.Application, 2, 300), false),
            new(3, new PageCode(FormId.Application, 1, 300), false),
            new(4, null, false),                                          // the 201SF: placed by hand
            new(5, new PageCode(FormId.Application, 1, 999), false),      // someone else's printout
            new(6, new PageCode(FormId.Application, 1, 300), false),      // scanned twice
        };
        var (placed, left) = FormSheets.Match(r, scan);
        Assert.Equal([new ScanAssignment(0, FormId.NekcaConsent, 1), new ScanAssignment(2, FormId.Application, 2), new ScanAssignment(3, FormId.Application, 1)], placed);
        Assert.Equal([1, 4, 5, 6], left.Select(l => l.ScanPage));
        Assert.True(left[0].Blank);
        Assert.Equal(300, FormSheets.PrintIdOf(scan, FormId.Application));

        // the Application's signed copy: page 1 is scan page 3, page 2 is scan page 2
        Assert.Equal([(true, 3), (true, 2)], FormSheets.Compose(2, placed.Where(p => p.Form == FormId.Application)));
        // a page not scanned comes from a fresh copy
        Assert.Equal([(true, 0), (false, 1), (false, 2)], FormSheets.Compose(3, [new ScanAssignment(0, FormId.EligibilityReview201SF, 1)]));
    }

    [Fact]
    public void Fingerprint_IgnoresMarkup_ButNotWhatTheFormSays()
    {
        var a = FormSheets.Fingerprint("<style>.v{color:red}</style><div class=\"sheet\"><span class=\"v\">Testy  Sampleton</span></div>");
        var b = FormSheets.Fingerprint("<div class=\"sheet x\"><b>Testy Sampleton</b></div>");
        var c = FormSheets.Fingerprint("<div class=\"sheet\"><span>Testy Sampletown</span></div>");
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void Names_AndWhichFormsShow()
    {
        Assert.Equal("T_Sampleton_application_signed_12_04_26", FormSheets.SignedFileName(FormId.Application, "Testy", "Sampleton", new DateOnly(2026, 12, 4)));
        Assert.Equal(PacketCatalog.ConsentForms.FileNamePattern,
            FormSheets.NamePattern([FormId.NekcaConsent, FormId.PartnersRelease, FormId.ThreeSquaresRelease, FormId.StatementOfUnderstanding], null, false, false));
        Assert.Equal(PacketCatalog.SingleFormPattern(FormId.FuelOrder), FormSheets.NamePattern([FormId.FuelOrder], null, false, false));
        Assert.Equal(PacketCatalog.CustomFileNamePattern, FormSheets.NamePattern([FormId.FuelOrder], null, false, true));
        Assert.DoesNotContain(FormId.EligibilityReview201SF, FormSheets.FormsFor(false, false));
        Assert.Contains(FormId.EligibilityReview201SF, FormSheets.FormsFor(true, false));
        Assert.DoesNotContain(FormId.ExpeditedSeasonalFuel, FormSheets.FormsFor(true, false));
    }
}
