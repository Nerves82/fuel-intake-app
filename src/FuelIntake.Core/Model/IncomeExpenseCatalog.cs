namespace FuelIntake.Core.Model;

/// <summary>One line of the Income/Expense worksheet: a stable key (stored in intake.json) and its printed label.</summary>
public sealed record WorksheetLine(string Key, string Label);

/// <summary>The Income/Expense worksheet lines, in form order. Keys must never change once files exist.</summary>
public static class IncomeExpenseCatalog
{
    public static readonly IReadOnlyList<WorksheetLine> IncomeLines =
    [
        new("Alimony", "Alimony/Other Spousal Support"),
        new("ChildSupport", "Child Support"),
        new("Earned", "Earned Income (employment/self-employment)"),
        new("Pension", "Pension/Retirement Income from Job"),
        new("SSA", "Social Security Retirement (SSA)"),
        new("SSDI", "Social Security Disability (SSDI)"),
        new("SSI", "Supplemental Social Security (SSI)"),
        new("Unemployment", "Unemployment"),
        new("VA", "VA Disability"),
        new("WorkersComp", "Worker's Compensation"),
        new("Other", "Other"),
    ];

    public static readonly IReadOnlyList<WorksheetLine> ExpenseLines =
    [
        new("AutoIns", "Auto Insurance"),
        new("AutoReg", "Auto Registration/Repair"),
        new("AutoLoan", "Auto Loan"),
        new("Childcare", "Childcare/Adult Care"),
        new("ChildSupport", "Child Support"),
        new("Cigarettes", "Cigarettes/Vapes"),
        new("CoPay", "CO Payments (Dr/Dentist)"),
        new("CreditCard", "Credit Card"),
        new("Electricity", "Electricity"),
        new("Entertainment", "Entertainment/Subscriptions"),
        new("Groceries", "Groceries"),
        new("Gas", "Gas"),
        new("Hygiene", "Hygiene/Laundry/Paper"),
        new("HomeHeating", "Home Heating"),
        new("HomeIns", "Home Insurance"),
        new("HomeRepairs", "Home Repairs"),
        new("Medical", "Medical Insurance/Expenses"),
        new("Loans", "Loans"),
        new("Rent", "Mortgage/Rent"),
        new("Plowing", "Plowing/Water/Sewer"),
        new("Phone", "Phone/WIFI"),
        new("Pets", "Vet/Pets"),
    ];

    /// <summary>
    /// Printed lines made of more than one entered line: the form's Phone/WIFI is phone plus WiFi/internet, entered
    /// separately (the "Phone" key keeps older files' combined amounts).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<WorksheetLine>> SplitExpenses = new Dictionary<string, IReadOnlyList<WorksheetLine>>
    {
        ["Phone"] = [new("Phone", "Phone"), new("Internet", "WiFi/Internet")],
    };

    /// <summary>The expense lines staff fill in, in form order: the printed lines with the split ones in their parts.</summary>
    public static readonly IReadOnlyList<WorksheetLine> ExpenseEntryLines =
        [.. ExpenseLines.SelectMany(l => SplitExpenses.TryGetValue(l.Key, out var parts) ? parts : [l])];

    /// <summary>A key's label: an entered line's own ("WiFi/Internet"), else the printed line's.</summary>
    public static string ExpenseLabel(string key) =>
        ExpenseEntryLines.FirstOrDefault(l => l.Key == key)?.Label ?? ExpenseLines.FirstOrDefault(l => l.Key == key)?.Label ?? key;

    /// <summary>What a printed line shows: its entered parts added together (blank when every part is blank).</summary>
    public static ExpenseAmounts? Printed(IReadOnlyDictionary<string, ExpenseAmounts> expenses, string printedKey)
    {
        var keys = SplitExpenses.TryGetValue(printedKey, out var parts) ? parts.Select(p => p.Key) : [printedKey];
        var found = keys.Select(k => expenses.GetValueOrDefault(k)).OfType<ExpenseAmounts>().ToList();
        if (found.Count == 0) return null;
        return new ExpenseAmounts { PaidLast30Days = Sum(found.Select(e => e.PaidLast30Days)), Bill = Sum(found.Select(e => e.Bill)) };
    }

    private static decimal? Sum(IEnumerable<decimal?> amounts)
    {
        var known = amounts.OfType<decimal>().ToList();
        return known.Count == 0 ? null : known.Sum();
    }
}
