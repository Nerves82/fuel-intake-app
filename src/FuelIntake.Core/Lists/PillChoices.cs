namespace FuelIntake.Core.Lists;

/// <summary>One thing that can be picked in a pill picker ("+" opens a list; picks show as pills with an ×).</summary>
/// <param name="Key">What's stored when it's picked.</param>
/// <param name="Section">The heading it's listed under; null for no heading.</param>
/// <param name="Locked">Shown, but can't be added or taken out here (no ×).</param>
public sealed record PillOption(string Key, string Name, string? Section = null, bool Locked = false);

/// <summary>
/// What a pill picker's list offers (Steve, Dec 2026: the "+" button that opens a list and adds the pick as a removable
/// pill is the standard control for choosing several things, across the NEKCA apps).
/// </summary>
public static class PillChoices
{
    /// <summary>
    /// Options not picked yet whose name has every typed word in it, in sections in the order the options first name
    /// them; each option once (the first section wins). Locked options aren't offered.
    /// </summary>
    public static IReadOnlyList<(string? Section, IReadOnlyList<PillOption> Options)> Offer(
        IEnumerable<PillOption> options, IReadOnlyCollection<string> selected, string? search)
    {
        var words = (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var seen = new HashSet<string>(selected, StringComparer.Ordinal);
        var sections = new List<(string? Section, List<PillOption> Options)>();
        foreach (var o in options)
        {
            if (o.Locked || !seen.Add(o.Key)) continue;
            if (!words.All(w => o.Name.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            var i = sections.FindIndex(s => s.Section == o.Section);
            if (i < 0) sections.Add((o.Section, [o])); else sections[i].Options.Add(o);
        }
        return sections.Select(s => (s.Section, (IReadOnlyList<PillOption>)s.Options)).ToList();
    }

    /// <summary>What Enter picks: the first option offered, once something is typed.</summary>
    public static PillOption? First(IEnumerable<PillOption> options, IReadOnlyCollection<string> selected, string? search) =>
        string.IsNullOrWhiteSpace(search) ? null : Offer(options, selected, search).SelectMany(s => s.Options).FirstOrDefault();

    /// <summary>The picks in the options' order (a picked key that's no longer an option stays, at the end).</summary>
    public static IReadOnlyList<string> InOrder(IEnumerable<PillOption> options, IEnumerable<string> picked)
    {
        var set = picked.ToList();
        var ordered = options.Select(o => o.Key).Distinct().Where(set.Contains).ToList();
        return [.. ordered, .. set.Where(k => !ordered.Contains(k)).Distinct()];
    }
}
