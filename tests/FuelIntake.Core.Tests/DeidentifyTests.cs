using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;
using FuelIntake.Core.TestData;

namespace FuelIntake.Core.Tests;

/// <summary>The de-identified PROD → DEV copy: nothing that identifies a person may survive it.</summary>
public class DeidentifyTests
{
    private static readonly DateOnly Today = new(2026, 12, 5);
    private const string Mark = "SENTINEL";

    public static IEnumerable<object[]> Samples() => SampleIntakes.All.Select(s => new object[] { s.Name });

    private static IntakeRecord Sample(string name) =>
        SampleIntakes.All.Single(s => s.Name == name).Build("Originalfirst", "Originallast", Today);

    [Theory]
    [MemberData(nameof(Samples))]
    public void Names_ssns_phones_addresses_and_birth_dates_are_replaced(string name)
    {
        var real = Sample(name);
        real.IsTestData = false;
        // names nobody would type as an answer, so finding one in the copy means it leaked
        for (var i = 1; i < real.Household.Count; i++)
            (real.Household[i].FirstName, real.Household[i].LastName) = ($"Origmember{i}", i % 2 == 0 ? real.Client.LastName : $"Origother{i}");
        real.Client.Email = "original.person@example.org";
        real.Notes.Add(new StaffNote { Text = "Originalfirst said her landlord is Originalneighbor" });
        var copy = Deidentify.Copy(real, 1234);
        var json = IntakeJson.Serialize(copy);

        Assert.True(copy.IsTestData);
        Assert.Empty(copy.Notes);
        Assert.Empty(copy.Activity);
        Assert.Empty(copy.Signatures);
        var personal = new List<string?> { real.Client.FirstName, real.Client.LastName, real.Client.Email, real.Client.AddressPhysical, real.Client.AddressMailing };
        foreach (var m in real.Household)
        {
            personal.AddRange([m.FirstName, m.LastName, m.Ssn, m.DateOfBirth?.ToString("yyyy-MM-dd")]);
            if (Digits(m.Ssn) is { Length: 9 } ssn) personal.Add(ssn);
        }
        if (real.Client.DateOfBirth is { } dob) personal.Add(dob.ToString("yyyy-MM-dd"));
        var values = new List<string>();
        Strings(JsonNode.Parse(json)!, values);
        foreach (var p in personal.Where(p => !string.IsNullOrWhiteSpace(p)))
            Assert.DoesNotContain(values, v => string.Equals(v, p, StringComparison.OrdinalIgnoreCase) || v.Contains(p!, StringComparison.OrdinalIgnoreCase) && p!.Length >= 9);
        if (Digits(real.Client.Phone) is { Length: >= 7 } phone) Assert.DoesNotContain(phone, Digits(json));
        Assert.DoesNotContain("Originalneighbor", json);

        foreach (var m in copy.Household.Where(m => !string.IsNullOrWhiteSpace(m.Ssn)))
            Assert.StartsWith("000", Digits(m.Ssn));
        Assert.Equal(real.Household.Count, copy.Household.Count);
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Choices_amounts_and_the_household_shape_are_kept(string name)
    {
        var real = Sample(name);
        var copy = Deidentify.Copy(real, 99);
        Assert.Equal(real.Client.City, copy.Client.City);
        Assert.Equal(real.Client.Zip, copy.Client.Zip);
        Assert.Equal(real.Application.Status, copy.Application.Status);
        Assert.Equal(real.Application.CrisisType, copy.Application.CrisisType);
        Assert.Equal(real.FuelElectric.Vendor, copy.FuelElectric.Vendor);
        Assert.Equal(real.Staff.AppDate, copy.Staff.AppDate);
        Assert.Equal(real.IncomeExpenses.Income, copy.IncomeExpenses.Income);
        Assert.Equal(real.Household.Select(m => (m.Relationship, m.Gender, m.IncomeSource)), copy.Household.Select(m => (m.Relationship, m.Gender, m.IncomeSource)));
        // birth dates move by at most half a year, so seniors stay seniors and children stay children
        foreach (var (r, c) in real.Household.Zip(copy.Household))
            if (r.DateOfBirth is { } d) Assert.InRange(c.DateOfBirth!.Value.DayNumber - d.DayNumber, -180, 180);
        // the client is household member 1: still the same (fake) person
        if (real.Household.Count > 0 && real.Household[0].FirstName == real.Client.FirstName)
            Assert.Equal(copy.Client.FirstName, copy.Household[0].FirstName);
        Assert.Equal(copy.Client.LastName, real.Household.Count > 0 && real.Household[0].LastName == real.Client.LastName ? copy.Household[0].LastName : copy.Client.LastName);
    }

    [Fact]
    public void The_same_seed_gives_the_same_fake_person_and_folder()
    {
        var real = Sample(SampleIntakes.All[1].Name);
        var a = Deidentify.Copy(real, 7);
        var b = Deidentify.Copy(real, 7);
        Assert.Equal(IntakeJson.Serialize(a), IntakeJson.Serialize(b));
        Assert.Equal(Deidentify.FolderName(a, 7), Deidentify.FolderName(b, 7));
        Assert.StartsWith(ClientFolders.TestPrefix, Deidentify.FolderName(a, 7));
        Assert.NotEqual(IntakeJson.Serialize(a), IntakeJson.Serialize(Deidentify.Copy(real, 8)));
    }

    /// <summary>
    /// Every text answer on the form, filled with a marker: after the copy, the marker may only be left in answers on the
    /// allow list. A field added to the form later fails this test until it is added to <see cref="Deidentify.Kept"/>
    /// (safe to copy) or <see cref="Deidentify.Faked"/>; until then the copy leaves it out.
    /// </summary>
    [Fact]
    public void Only_answers_on_the_allow_list_are_copied_as_they_are()
    {
        var real = new IntakeRecord();
        Fill(real, 0);
        var json = JsonNode.Parse(IntakeJson.Serialize(Deidentify.Copy(real, 5)))!;
        var leaked = new List<string>();
        Find(json, "", leaked);
        Assert.All(leaked, p => Assert.Contains(p, Deidentify.Kept));
        Assert.DoesNotContain(leaked, Deidentify.Faked.Contains);
    }

    [Fact]
    public void Every_path_on_the_lists_is_on_the_form()
    {
        var real = new IntakeRecord();
        Fill(real, 0);
        var paths = new HashSet<string>();
        Paths(JsonNode.Parse(IntakeJson.Serialize(real))!, "", paths);
        Assert.All(Deidentify.Kept.Concat(Deidentify.Faked), p => Assert.Contains(p, paths));
    }

    private static void Find(JsonNode node, string path, List<string> leaked)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o) if (v is not null) Find(v, path.Length == 0 ? k : $"{path}.{k}", leaked);
                break;
            case JsonArray a:
                foreach (var v in a) if (v is not null) Find(v, path + "[]", leaked);
                break;
            case JsonValue v when v.TryGetValue<string>(out var s) && s.Contains(Mark, StringComparison.Ordinal):
                leaked.Add(path);
                break;
        }
    }

    private static void Strings(JsonNode node, List<string> values)
    {
        switch (node)
        {
            case JsonObject o: foreach (var (_, v) in o) if (v is not null) Strings(v, values); break;
            case JsonArray a: foreach (var v in a) if (v is not null) Strings(v, values); break;
            case JsonValue v when v.TryGetValue<string>(out var s): values.Add(s); break;
        }
    }

    private static void Paths(JsonNode node, string path, HashSet<string> paths)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o) if (v is not null) Paths(v, path.Length == 0 ? k : $"{path}.{k}", paths);
                break;
            case JsonArray a:
                foreach (var v in a) if (v is not null) Paths(v, path + "[]", paths);
                break;
            default:
                paths.Add(path);
                break;
        }
    }

    /// <summary>Puts a marker in every text answer, a date in every date, and one entry in every list, all the way down.</summary>
    private static void Fill(object target, int depth)
    {
        if (depth > 6) return;
        foreach (var p in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
        {
            var t = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            if (t == typeof(string) && p.CanWrite) p.SetValue(target, $"{Mark} {p.Name}");
            else if (t == typeof(DateOnly) && p.CanWrite) p.SetValue(target, new DateOnly(1971, 2, 3));
            else if (t == typeof(DateTimeOffset) && p.CanWrite) p.SetValue(target, new DateTimeOffset(1971, 2, 3, 4, 5, 6, TimeSpan.Zero));
            else if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            {
                var list = (IList)(p.GetValue(target) ?? Activator.CreateInstance(t)!);
                var e = t.GetGenericArguments()[0];
                if (e == typeof(string)) list.Add($"{Mark} {p.Name}[]");
                else if (e.IsClass && Make(e) is { } item)
                {
                    Fill(item, depth + 1);
                    list.Add(item);
                }
                if (p.CanWrite) p.SetValue(target, list);
            }
            else if (t.IsClass && t.Namespace?.StartsWith("FuelIntake", StringComparison.Ordinal) == true)
            {
                var value = p.GetValue(target);
                if (value is null && p.CanWrite) p.SetValue(target, value = Make(t));
                if (value is not null) Fill(value, depth + 1);
            }
        }
    }

    /// <summary>A new object; records whose constructor takes the values get the marker for every text parameter.</summary>
    private static object? Make(Type t)
    {
        if (t.GetConstructor(Type.EmptyTypes) is not null) return Activator.CreateInstance(t);
        var ctor = t.GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
        return ctor?.Invoke(ctor.GetParameters().Select(p => p.ParameterType == typeof(string) ? $"{Mark} {p.Name}" : null).ToArray());
    }

    private static string Digits(string? s) => new((s ?? "").Where(char.IsAsciiDigit).ToArray());
}
