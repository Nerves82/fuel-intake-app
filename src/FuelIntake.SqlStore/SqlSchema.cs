using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace FuelIntake.SqlStore;

/// <summary>
/// Creates or upgrades the tables from the numbered scripts in Schema/ (001_..., 002_...), each once, recorded in
/// crm.SchemaVersion. For the DEV database only: PROD changes will run from GitHub Actions, not from an app.
/// </summary>
public static partial class SqlSchema
{
    public sealed record Script(int Version, string Name, string Sql);

    public static IReadOnlyList<Script> Scripts { get; } = LoadScripts();

    public static int LatestVersion => Scripts.Max(s => s.Version);

    /// <summary>Runs the scripts the database hasn't had yet. Returns how many ran.</summary>
    public static async Task<int> ApplyAsync(string connectionString, CancellationToken ct = default)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync(ct);
        var applied = new HashSet<int>();
        await using (var cmd = new SqlCommand("IF OBJECT_ID('crm.SchemaVersion') IS NOT NULL SELECT Version FROM crm.SchemaVersion", conn))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) applied.Add(reader.GetInt32(0));

        var ran = 0;
        foreach (var script in Scripts.Where(s => !applied.Contains(s.Version)))
        {
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            foreach (var batch in Batches(script.Sql))
            {
                await using var cmd = new SqlCommand(batch, conn, tx);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await using (var cmd = new SqlCommand("INSERT crm.SchemaVersion (Version, Script) VALUES (@v, @s)", conn, tx))
            {
                cmd.Parameters.AddWithValue("@v", script.Version);
                cmd.Parameters.AddWithValue("@s", script.Name);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
            ran++;
        }
        return ran;
    }

    /// <summary>Splits a script on lines holding only "GO", like sqlcmd.</summary>
    public static IEnumerable<string> Batches(string sql) =>
        GoLine().Split(sql).Select(b => b.Trim()).Where(b => b.Length > 0);

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoLine();

    private static List<Script> LoadScripts()
    {
        var asm = typeof(SqlSchema).Assembly;
        var list = new List<Script>();
        foreach (var res in asm.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)))
        {
            // "FuelIntake.SqlStore.Schema.001_crm_core.sql" -> "001_crm_core.sql", version 1
            var name = res[(res.IndexOf(".Schema.", StringComparison.Ordinal) + ".Schema.".Length)..];
            using var stream = asm.GetManifestResourceStream(res)!;
            using var text = new StreamReader(stream);
            list.Add(new Script(int.Parse(name[..3], System.Globalization.CultureInfo.InvariantCulture), name, text.ReadToEnd()));
        }
        return list.OrderBy(s => s.Version).ToList();
    }
}
