using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;
using Xunit;

namespace FuelIntake.Core.Tests;

public class PhoneWifiTests
{
    [Fact]
    public void PhoneAndWifi_AreEnteredSeparately_InFormOrder()
    {
        var keys = IncomeExpenseCatalog.ExpenseEntryLines.Select(l => l.Key).ToList();
        Assert.Equal(IncomeExpenseCatalog.ExpenseLines.Count + 1, keys.Count);
        Assert.Equal(keys.IndexOf("Phone") + 1, keys.IndexOf("Internet"));
        Assert.Equal("WiFi/Internet", IncomeExpenseCatalog.ExpenseLabel("Internet"));
        Assert.Equal("Phone", IncomeExpenseCatalog.ExpenseLabel("Phone"));
        Assert.Equal("Mortgage/Rent", IncomeExpenseCatalog.ExpenseLabel("Rent"));
        // the printed form keeps its one Phone/WIFI line
        Assert.Contains(IncomeExpenseCatalog.ExpenseLines, l => l.Key == "Phone" && l.Label == "Phone/WIFI");
        Assert.DoesNotContain(IncomeExpenseCatalog.ExpenseLines, l => l.Key == "Internet");
    }

    [Fact]
    public void TheFormsPhoneWifiLine_AddsThemTogether()
    {
        var e = new Dictionary<string, ExpenseAmounts>
        {
            ["Phone"] = new() { PaidLast30Days = 45m, Bill = 45m },
            ["Internet"] = new() { PaidLast30Days = 60m },
            ["Rent"] = new() { Bill = 800m },
        };
        var printed = IncomeExpenseCatalog.Printed(e, "Phone")!;
        Assert.Equal(105m, printed.PaidLast30Days);
        Assert.Equal(45m, printed.Bill);                         // only the phone has a bill
        Assert.Equal(800m, IncomeExpenseCatalog.Printed(e, "Rent")!.Bill);
        Assert.Null(IncomeExpenseCatalog.Printed(e, "Rent")!.PaidLast30Days);
        Assert.Null(IncomeExpenseCatalog.Printed(e, "Gas"));     // nothing entered: blank on the form

        e.Remove("Phone");                                       // WiFi only
        Assert.Equal(60m, IncomeExpenseCatalog.Printed(e, "Phone")!.PaidLast30Days);
    }

    [Fact]
    public void TotalsCountBoth()
    {
        var r = new IntakeRecord { IsTestData = true };
        r.IncomeExpenses.Expenses["Phone"] = new() { PaidLast30Days = 45m };
        r.IncomeExpenses.Expenses["Internet"] = new() { PaidLast30Days = 60m };
        Assert.Equal(105m, new IntakeCalculations(r, FakeIntake.Context()).ExpensesPaidTotal);
    }

    [Fact]
    public void OlderFiles_KeepTheirCombinedAmountUnderPhone()
    {
        var r = IntakeJson.Deserialize("""{"incomeExpenses":{"expenses":{"Phone":{"paidLast30Days":95,"bill":95}}}}""");
        Assert.Equal(95m, IncomeExpenseCatalog.Printed(r.IncomeExpenses.Expenses, "Phone")!.Bill);
    }
}
