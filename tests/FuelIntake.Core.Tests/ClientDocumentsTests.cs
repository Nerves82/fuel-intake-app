using System.Text;
using FuelIntake.Core.Documents;

namespace FuelIntake.Core.Tests;

public class ClientDocumentsTests
{
    private static byte[] Pdf => Encoding.ASCII.GetBytes("%PDF-1.7\n% fake test pdf\n%%EOF");

    [Fact]
    public void NeverReplacesAFileAlreadyThere()
    {
        string[] existing = ["Pay stub.pdf", "Pay stub (2).pdf", "intake.json"];
        Assert.Equal("Pay stub (3).pdf", ClientDocuments.UniqueName("Pay stub.pdf", existing));
        Assert.Equal("pay stub (3).pdf", ClientDocuments.UniqueName("pay stub.PDF", existing)); // names differ only by case on Windows
        Assert.Equal("Disconnect notice.pdf", ClientDocuments.UniqueName(@"C:\Users\x\Downloads\Disconnect notice.pdf", existing));
        Assert.Equal("Notice 12_01.pdf", ClientDocuments.UniqueName("Notice 12:01.pdf", []));
        Assert.Equal("Document.pdf", ClientDocuments.UniqueName(".pdf", []));
    }

    [Fact]
    public void OnlyRealPdfs_AndTwoWithTheSameNameBothGetIn()
    {
        var plan = ClientDocuments.PlanAdd(
        [
            new("Letter.pdf", Pdf), new("Letter.pdf", Pdf), new("photo.pdf", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10]),
            new("empty.pdf", []),
        ], ["Letter.pdf"]);
        Assert.Equal("Letter (2).pdf|Letter (3).pdf", string.Join("|", plan.Add.Select(a => a.SaveAs)));
        Assert.Equal(2, plan.Skipped.Count);
        Assert.Contains(plan.Skipped, s => s.StartsWith("photo.pdf: not a PDF", StringComparison.Ordinal));
    }

    [Fact]
    public void TooBig_IsSkipped()
    {
        var big = new byte[ClientDocuments.MaxBytes + 1];
        Encoding.ASCII.GetBytes("%PDF-").CopyTo(big, 0);
        var plan = ClientDocuments.PlanAdd([new("Huge.pdf", big)], []);
        Assert.Empty(plan.Add);
        Assert.Contains("bigger than 50 MB", Assert.Single(plan.Skipped));
    }

    [Fact]
    public void OnlyPdfsCanBeDeleted_NeverTheIntakeRecord()
    {
        Assert.True(ClientDocuments.CanDelete("Pay stub.pdf"));
        Assert.True(ClientDocuments.CanDelete("NOTICE.PDF"));
        Assert.False(ClientDocuments.CanDelete("intake.json"));
        Assert.False(ClientDocuments.CanDelete(@"..\other client\Pay stub.pdf"));
    }

    [Fact]
    public void DeletingADocument_IsInTheHistory()
    {
        var r = new FuelIntake.Core.Model.IntakeRecord();
        var by = new FuelIntake.Core.Model.StaffStamp("Pat Example", null);
        FuelIntake.Core.Activity.ActivityLog.DocumentDeleted(r, by, new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero), "Pay stub.pdf");
        var g = Assert.Single(FuelIntake.Core.Activity.ActivityLog.Group(r.Activity, TimeZoneInfo.Utc));
        Assert.Equal("deleted a document", g.Summary);
        Assert.Equal("Pay stub.pdf", Assert.Single(Assert.Single(g.NoteEntries).Changes).From);
    }
}
