using FuelIntake.Core.Activity;
using FuelIntake.Core.Forms;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;
using FuelIntake.Core.Validation;
using Xunit;

namespace FuelIntake.Core.Tests;

public class MultipleIncomeTests
{
    private static HouseholdMember TwoIncomes() => new()
    {
        Ssn = "000-12-3401", Disabled = "N", IncomePerMonth = 900m, IncomeSource = "Employment",
        MoreIncomes = [new() { Amount = 400m, Source = "Social Security Retirement (SSA)" }],
    };

    [Fact]
    public void AMembersIncomes_AddUp()
    {
        var m = TwoIncomes();
        Assert.Equal(1300m, IntakeCalculations.MemberIncomeTotal(m));
        Assert.Equal("Employment, Social Security Retirement (SSA)", IntakeCalculations.IncomeSourceText(m));
        Assert.Equal(["Employment", "Social Security Retirement (SSA)"], IntakeCalculations.IncomeSources(m).ToArray());
    }

    [Fact]
    public void OneIncome_PrintsAsBefore()
    {
        var m = new HouseholdMember { IncomePerMonth = 1250m, IncomeSource = "Social Security Retirement (SSA)" };
        var r = new IntakeRecord { IsTestData = true, Household = [m] };
        var view = new IntakeCalculations(r, FakeIntake.Context()).Members[0];
        Assert.Equal("$1,250.00/mo - Social Security Retirement (SSA)", IntakeCalculations.IncomeText(view));
        Assert.Equal(1250m, IntakeCalculations.MemberIncomeTotal(m));
        Assert.Null(IntakeCalculations.MemberIncomeTotal(new HouseholdMember()));
    }

    [Fact]
    public void TheAccessLine_ShowsTheTotalAndEachPart()
    {
        var r = new IntakeRecord { IsTestData = true, Household = [TwoIncomes()] };
        r.Household[0].MoreIncomes.Add(new() { Amount = 50m, Source = "Other", SourceOther = "help from family" });
        var c = new IntakeCalculations(r, FakeIntake.Context());
        Assert.Equal("$1,350.00/mo - Employment $900.00; Social Security Retirement (SSA) $400.00; Other: help from family $50.00",
            IntakeCalculations.IncomeText(c.Members[0]));
        Assert.Equal(1350m, c.HouseholdIncomeColumnTotal);
    }

    [Fact]
    public void BlankExtraRows_AreIgnored()
    {
        var m = new HouseholdMember { IncomePerMonth = 500m, IncomeSource = "Employment", MoreIncomes = [new()] };
        Assert.Single(IntakeCalculations.Incomes(m));
        Assert.Equal(500m, IntakeCalculations.MemberIncomeTotal(m));
    }

    [Fact]
    public void ExtraIncomes_AreChecked_LikeTheFirst()
    {
        var r = new IntakeRecord { IsTestData = true };
        r.Client.FirstName = "Testy"; r.Client.LastName = "Sampleton";
        r.Household = [new() { IncomePerMonth = 100m, IncomeSource = "Employment",
            MoreIncomes = [new() { Amount = -5m, Source = "Other" }] }];
        var issues = IntakeValidator.Validate(r, new IntakeCalculations(r, FakeIntake.Context()), FakeIntake.Today);
        Assert.Contains(issues, i => i.Path == "household[0].moreIncomes[0].amount" && i.Severity == IssueSeverity.Error);
        Assert.Contains(issues, i => i.Path == "household[0].moreIncomes[0].sourceOther");
    }

    [Fact]
    public void Access_AsksForTheVerifiedDate_WhenOnlyAnExtraIncomeIsFilled()
    {
        var r = new IntakeRecord { IsTestData = true };
        r.Client.FirstName = "Testy"; r.Client.LastName = "Sampleton";
        r.Household = [new() { Ssn = "000-12-3401", Disabled = "N", MoreIncomes = [new() { Amount = 300m, Source = "Pension" }] }];
        Assert.Contains("Head of household: income verified date", AccessVerification.StillBlank(r, new IntakeCalculations(r, FakeIntake.Context())));
    }

    [Fact]
    public void SavedAndReadBack_AndOlderFilesHaveNone()
    {
        var r = new IntakeRecord { IsTestData = true, Household = [TwoIncomes()] };
        var back = IntakeJson.Deserialize(IntakeJson.Serialize(r));
        Assert.Equal(400m, Assert.Single(back.Household[0].MoreIncomes).Amount);
        var old = IntakeJson.Deserialize("""{"household":[{"incomePerMonth":700,"incomeSource":"Pension"}]}""");
        Assert.Empty(old.Household[0].MoreIncomes);
        Assert.Equal(700m, IntakeCalculations.MemberIncomeTotal(old.Household[0]));
    }

    [Fact]
    public void History_NamesTheExtraIncome()
    {
        Assert.Equal("Household member 1 › Income 2 › Amount", ActivityLog.Describe("household[0].moreIncomes[0].amount"));
    }

    [Fact]
    public void ScreenFields_FindTheirPaths()
    {
        var r = new IntakeRecord { IsTestData = true, Household = [TwoIncomes()] };
        Assert.Equal("household[0].moreIncomes[0].amount", new RecordPaths(r).PathOf(r.Household[0].MoreIncomes[0], "Amount"));
    }
}
