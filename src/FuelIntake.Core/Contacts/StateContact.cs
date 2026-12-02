namespace FuelIntake.Core.Contacts;

/// <summary>A State of Vermont office staff email from the app (Settings → State of Vermont).</summary>
/// <param name="Name">How staff pick it, e.g. "ESD St. Johnsbury District Office".</param>
/// <param name="Emails">One or more addresses (any separators).</param>
public sealed record StateContact(string Name, string? Emails)
{
    public static StateContact? Find(IEnumerable<StateContact> contacts, string? name) =>
        string.IsNullOrWhiteSpace(name) ? null
        : contacts.FirstOrDefault(c => string.Equals(c.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
}
