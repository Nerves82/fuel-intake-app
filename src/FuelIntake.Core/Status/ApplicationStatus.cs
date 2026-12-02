using FuelIntake.Core.Model;

namespace FuelIntake.Core.Status;

/// <summary>
/// Where an application stands (Steve, 2026-12-02): picked from an agency-wide list kept in Settings → Statuses, shown
/// in the header while the application is open and as a badge in the clients list. A status removed from the list
/// stays on the applications that have it, marked "not in the list".
/// </summary>
public static class ApplicationStatuses
{
    /// <summary>Starting list (staff change it in Settings).</summary>
    public static List<string> Defaults() =>
    [
        "New", "Waiting on client", "Ready for review", "Fuel ordered / pledge sent", "Delivered", "Invoice received",
        "Uploaded to GoEngage", "Closed", "Denied",
    ];

    /// <summary>Distinct badge colours; the 9th status reuses the 1st's.</summary>
    public const int Colors = 9;

    /// <summary>A cleaned list for saving: trimmed, no blanks, no repeats (any case), in the order given.</summary>
    public static List<string> Clean(IEnumerable<string?> names)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return names.Select(n => n?.Trim() ?? "").Where(n => n.Length > 0 && seen.Add(n)).ToList();
    }
}

/// <summary>An application's status as a badge: its colour follows its place in the list.</summary>
public sealed record StatusBadge(string Name, int Color, bool Unknown)
{
    public string Label => Unknown ? $"{Name} · not in the list" : Name;

    public static StatusBadge? For(IntakeRecord? r, AgencySettings settings)
    {
        var name = r?.Application.Status?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        var i = settings.Statuses.FindIndex(s => string.Equals(s.Trim(), name, StringComparison.OrdinalIgnoreCase));
        return i < 0 ? new StatusBadge(name, -1, true) : new StatusBadge(settings.Statuses[i].Trim(), i % ApplicationStatuses.Colors, false);
    }
}
