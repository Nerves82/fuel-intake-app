using FuelIntake.Core.Lists;

namespace FuelIntake.Core.Tests;

/// <summary>The "+" pill picker's list: what it offers and what Enter picks.</summary>
public class PillChoicesTests
{
    private static readonly PillOption Intake = new("Intake1", "Intake page 1", "Forms");
    private static readonly PillOption Order = new("FuelOrder", "Fuel Order", "Forms");
    private static readonly PillOption Consent = new("Consent", "Consent to share", "Other");
    private static readonly PillOption Locked = new("Locked", "Locked form", "Other", Locked: true);

    [Fact]
    public void Offers_what_isnt_picked_in_sections_each_once()
    {
        var offer = PillChoices.Offer([Intake, Order, Consent, Intake with { Section = "Other" }, Locked], ["FuelOrder"], null);
        Assert.Equal(["Forms", "Other"], offer.Select(s => s.Section));
        Assert.Equal(["Intake1"], offer[0].Options.Select(o => o.Key));
        Assert.Equal(["Consent"], offer[1].Options.Select(o => o.Key));
    }

    [Fact]
    public void Typing_narrows_by_every_word_and_enter_picks_the_first()
    {
        PillOption[] all = [Intake, Order, Consent];
        Assert.Equal(["Intake1"], PillChoices.Offer(all, [], "PAGE intake").SelectMany(s => s.Options).Select(o => o.Key));
        Assert.Empty(PillChoices.Offer(all, [], "nothing"));
        Assert.Equal("FuelOrder", PillChoices.First(all, [], "fuel")!.Key);
        Assert.Null(PillChoices.First(all, [], " "));
    }

    [Fact]
    public void Picks_keep_the_lists_order()
    {
        Assert.Equal(["Intake1", "Consent", "Gone"], PillChoices.InOrder([Intake, Order, Consent], ["Consent", "Gone", "Intake1"]));
    }
}
