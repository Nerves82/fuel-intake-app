using FuelIntake.Core.Model;

namespace FuelIntake.Core.Activity;

/// <summary>An application's open to-dos, for the banner and the clients-list badge.</summary>
public sealed record TodoSummary(int Open, int Overdue, DateOnly? NextDue)
{
    public string Label => Overdue > 0
        ? $"{Open} to-do{(Open == 1 ? "" : "s")} · {Overdue} overdue"
        : $"{Open} to-do{(Open == 1 ? "" : "s")}";

    /// <summary>Null when nothing is open.</summary>
    public static TodoSummary? For(IntakeRecord? r, DateOnly today)
    {
        var open = r?.Notes.Where(n => n.IsOpenTodo).ToList() ?? [];
        if (open.Count == 0) return null;
        return new TodoSummary(open.Count, open.Count(n => n.IsOverdue(today)), open.Select(n => n.Due).Where(d => d is not null).Min());
    }

    /// <summary>Open to-dos, most urgent first: overdue, then by due date (none last), then oldest.</summary>
    public static IReadOnlyList<StaffNote> OpenInOrder(IntakeRecord r) =>
        r.Notes.Where(n => n.IsOpenTodo).OrderBy(n => n.Due ?? DateOnly.MaxValue).ThenBy(n => n.At).ToList();
}
