using FuelIntake.Core.Activity;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;

namespace FuelIntake.Core.Tests;

public class TodoTests
{
    private static readonly StaffStamp Pat = new("Pat Example", "pat@example.org");
    private static readonly StaffStamp Sam = new("Sam Sample", null);
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.FromHours(-5));
    private static readonly DateOnly Today = new(2026, 12, 2);

    [Fact]
    public void OpenToDos_AreCounted_OverdueFirst()
    {
        var r = FakeIntake.Family();
        Assert.Null(TodoSummary.For(r, Today));
        ActivityLog.AddNote(r, Pat, Now, "Just a note");
        ActivityLog.AddNote(r, Pat, Now, "Call vendor", todo: true);
        ActivityLog.AddNote(r, Pat, Now, "Get pay stub", todo: true, due: Today.AddDays(-1));
        ActivityLog.AddNote(r, Pat, Now, "Send 201SF", todo: true, due: Today.AddDays(3));
        var t = TodoSummary.For(r, Today)!;
        Assert.Equal((3, 1, Today.AddDays(-1)), (t.Open, t.Overdue, t.NextDue));
        Assert.Equal("3 to-dos · 1 overdue", t.Label);
        Assert.Equal("Get pay stub|Send 201SF|Call vendor", string.Join("|", TodoSummary.OpenInOrder(r).Select(n => n.Text)));
        Assert.Equal("Added a to-do", r.Activity[^1].Action);
    }

    [Fact]
    public void Done_IsLogged_KeepsTheNote_AndCanBeReopened()
    {
        var r = FakeIntake.Family();
        var todo = ActivityLog.AddNote(r, Pat, Now, "Get pay stub", todo: true, due: Today.AddDays(-2));
        Assert.True(ActivityLog.SetTodoDone(r, todo.Id, true, Sam, Now.AddHours(1)));
        Assert.False(todo.IsOpenTodo);
        Assert.False(todo.IsOverdue(Today));
        Assert.Equal("Sam Sample", todo.DoneBy!.Name);
        Assert.Null(TodoSummary.For(r, Today));
        Assert.Single(r.Notes);
        Assert.Equal("Finished a to-do", r.Activity[^1].Action);
        Assert.False(ActivityLog.SetTodoDone(r, todo.Id, true, Sam, Now)); // already done: nothing logged
        Assert.True(ActivityLog.SetTodoDone(r, todo.Id, false, Pat, Now.AddHours(2)));
        Assert.Equal("Reopened a to-do", r.Activity[^1].Action);
        Assert.Null(todo.DoneBy);
        var plain = ActivityLog.AddNote(r, Pat, Now, "Not a to-do");
        Assert.False(ActivityLog.SetTodoDone(r, plain.Id, true, Pat, Now));
    }

    [Fact]
    public void ToDos_AreSavedWithTheRecord()
    {
        var r = FakeIntake.Family();
        var todo = ActivityLog.AddNote(r, Pat, Now, "Get pay stub", todo: true, due: Today);
        var back = IntakeJson.Deserialize(IntakeJson.Serialize(r))!;
        var n = back.Notes.Single(x => x.Id == todo.Id);
        Assert.True(n.IsTodo);
        Assert.Equal(Today, n.Due);
        Assert.True(n.IsOpenTodo);
        // notes saved before to-dos existed read as plain notes
        Assert.DoesNotContain(IntakeJson.Deserialize(IntakeJson.Serialize(FakeIntake.Family()))!.Notes, x => x.IsTodo);
    }
}
