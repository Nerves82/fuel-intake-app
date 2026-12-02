using System.Text.Json;
using FuelIntake.Core.Model;
using FuelIntake.Core.Status;

namespace FuelIntake.Core.Tests;

public class ApplicationStatusTests
{
    [Fact]
    public void Badge_FollowsTheList_AndARemovedStatusStaysMarked()
    {
        var settings = new AgencySettings { Statuses = ["New", "Waiting on client", "Closed"] };
        var r = FakeIntake.Family();
        Assert.Null(StatusBadge.For(r, settings));
        r.Application.Status = "waiting on client";
        var b = StatusBadge.For(r, settings)!;
        Assert.Equal(("Waiting on client", 1, false), (b.Name, b.Color, b.Unknown));
        r.Application.Status = "Pending supervisor";
        b = StatusBadge.For(r, settings)!;
        Assert.True(b.Unknown);
        Assert.Equal("Pending supervisor · not in the list", b.Label);
    }

    [Fact]
    public void Clean_DropsBlanksAndRepeats_KeepsOrder() =>
        Assert.Equal("Closed|New", string.Join("|", ApplicationStatuses.Clean([" Closed ", "", null, "New", "closed"])));

    [Fact]
    public void SettingsSavedBefore_GetTheStartingList_AnEmptiedListStaysEmpty()
    {
        Assert.Equal(string.Join("|", ApplicationStatuses.Defaults()), string.Join("|", JsonSerializer.Deserialize<AgencySettings>("{}")!.Statuses));
        Assert.Empty(JsonSerializer.Deserialize<AgencySettings>("{\"Statuses\":[]}")!.Statuses);
        Assert.Equal(9, ApplicationStatuses.Defaults().Count);
    }
}
