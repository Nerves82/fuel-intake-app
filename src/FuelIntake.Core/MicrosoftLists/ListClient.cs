namespace FuelIntake.Core.MicrosoftLists;

/// <summary>Column kinds the vendor list cares about (SharePoint has more; they count as <see cref="Other"/>).</summary>
public enum ListColumnType { Text, Note, Choice, Number, Boolean, DateTime, Person, Other }

/// <summary>A List column: its internal name (what Graph uses in fields), the name people see, and its choices.</summary>
/// <param name="Multi">A choice column that holds several values (checkboxes).</param>
public sealed record ListColumn(string Name, string DisplayName, ListColumnType Type, IReadOnlyList<string> Choices,
    bool AllowsFillIn = false, bool ReadOnly = false, bool Multi = false, bool Hidden = false)
{
    public ListColumn(string name, string displayName, ListColumnType type) : this(name, displayName, type, []) { }
}

/// <summary>
/// One List row. Field values are normalized: text and single choices are strings, several choices are string[],
/// numbers are double, yes/no is bool.
/// </summary>
public sealed record ListItem(int Id, IReadOnlyDictionary<string, object?> Fields)
{
    public object? this[string name] => Fields.GetValueOrDefault(name);
}

/// <summary>
/// Reads and writes one Microsoft List as the signed-in person (so it can only do what they could do in Lists).
/// <see cref="GraphListClient"/> talks to Microsoft Graph; <see cref="TestData.FakeListClient"/> is a pretend List.
/// </summary>
public interface IListClient
{
    Task<IReadOnlyList<ListColumn>> GetColumnsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ListItem>> GetItemsAsync(CancellationToken ct = default);
    /// <summary>Adds a row; returns its id.</summary>
    Task<int> CreateItemAsync(IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default);
    Task UpdateItemAsync(int id, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default);
    Task DeleteItemAsync(int id, CancellationToken ct = default);
    /// <summary>The signed-in person's name and email.</summary>
    Task<(string Name, string? Email)> GetMeAsync(CancellationToken ct = default);
}

/// <summary>Something went wrong talking to the List: the message is safe to show (it never contains List data).</summary>
public sealed class ListException(string message, Exception? inner = null) : Exception(message, inner);
