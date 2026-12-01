using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;

namespace FuelIntake.SqlStore;

/// <summary>The searchable client columns (crm.Client).</summary>
public sealed record ClientRow(
    string? FirstName, string? LastName, DateOnly? DateOfBirth, string? Phone, string? Email,
    string? Address, string? City, string? State, string? Zip, bool IsTestData);

/// <summary>One household member (crm.HouseholdMember). Position 1 is the client.</summary>
public sealed record MemberRow(int Position, string? FirstName, string? LastName, DateOnly? DateOfBirth, byte[]? SsnCipher, string? SsnLast4);

/// <summary>An intake split into the CRM's tables: client columns, household rows, and the form answers as JSON.</summary>
public sealed record IntakeRowSet(ClientRow Client, IReadOnlyList<MemberRow> Members, string? CaseNumber, int FormVersion, string AnswersJson);

/// <summary>
/// Turns an <see cref="IntakeRecord"/> into rows for the database and back. The JSON answers are intake.json with every
/// SSN removed; SSNs go only to crm.HouseholdMember, encrypted. Nothing is lost: <see cref="Join"/> gives back the same record.
/// </summary>
public static class IntakeRows
{
    public const string Program = "CrisisFuel";

    public static IntakeRowSet Split(IntakeRecord record, ISsnProtector ssns)
    {
        var c = record.Client;
        var client = new ClientRow(Trim(c.FirstName), Trim(c.LastName), c.DateOfBirth, Trim(c.Phone), Trim(c.Email),
            Trim(c.AddressPhysical), Trim(c.City), Trim(c.State), Trim(c.Zip), record.IsTestData);

        var members = new List<MemberRow>();
        for (var i = 0; i < record.Household.Count; i++)
        {
            var m = record.Household[i];
            // member 1's name and birth date are the client's (IntakeCalculations.Members)
            var first = i == 0 ? client.FirstName : Trim(m.FirstName);
            var last = i == 0 ? client.LastName : Trim(m.LastName);
            var dob = i == 0 ? c.DateOfBirth : m.DateOfBirth;
            var ssn = Trim(m.Ssn);
            members.Add(new MemberRow(i + 1, first, last, dob,
                ssn is null ? null : ssns.Protect(ssn), ssn is null ? null : LastFour(ssn)));
        }

        // the answers keep every field except SSNs (copied through JSON so the caller's record is untouched)
        var answers = IntakeJson.Deserialize(IntakeJson.Serialize(record));
        foreach (var m in answers.Household) m.Ssn = null;
        return new IntakeRowSet(client, members, Trim(record.Staff.CaseNumber), record.FormatVersion, IntakeJson.Serialize(answers));
    }

    /// <summary>The record again: the JSON answers with the SSNs put back from the household rows.</summary>
    public static IntakeRecord Join(string answersJson, IEnumerable<MemberRow> members, ISsnProtector ssns)
    {
        var record = IntakeJson.Deserialize(answersJson);
        foreach (var row in members)
        {
            var i = row.Position - 1;
            if (i < 0 || i >= record.Household.Count) continue;
            record.Household[i].Ssn = row.SsnCipher is null ? null : ssns.Unprotect(row.SsnCipher);
        }
        return record;
    }

    /// <summary>"6789" from any SSN text with at least four digits, else null.</summary>
    public static string? LastFour(string? ssn)
    {
        var digits = new string((ssn ?? "").Where(char.IsAsciiDigit).ToArray());
        return digits.Length >= 4 ? digits[^4..] : null;
    }

    private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
