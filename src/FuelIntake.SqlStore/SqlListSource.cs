using System.Text.Json;
using FuelIntake.Core.Compliance;
using FuelIntake.Core.Contacts;
using FuelIntake.Core.Hosting;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;
using Microsoft.Data.SqlClient;

namespace FuelIntake.SqlStore;

/// <summary>
/// Staff, vendors, agency settings and compliance standards from crm.AppDocument instead of "_Fuel Intake Settings".
/// The JSON is the same as the files'. A list that isn't in the database yet reads as the app's defaults (no staff,
/// the built-in vendor list, default settings and standards), exactly like a new settings folder.
/// </summary>
public sealed class SqlListSource(string connectionString, ICurrentUser? user = null) : IListSource
{
    public const string App = "FuelIntake";

    /// <summary>The document names, matching the settings folder's file names without ".json".</summary>
    public static readonly IReadOnlyList<string> Names = ["staff", "vendors", "settings", "compliance"];

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public async Task<StaffDirectory> GetStaffAsync(CancellationToken ct = default) =>
        new(await ReadAsync<List<StaffMember>>("staff", ct) ?? []);

    public async Task<VendorDirectory> GetVendorsAsync(CancellationToken ct = default)
    {
        var list = await ReadAsync<List<Vendor>>("vendors", ct);
        return new(list is { Count: > 0 } ? list : VendorCsv.BuiltIn().Vendors.ToList());
    }

    public async Task<AgencySettings> GetSettingsAsync(CancellationToken ct = default) =>
        await ReadAsync<AgencySettings>("settings", ct) ?? new AgencySettings();

    public async Task<ComplianceSettings> GetComplianceAsync(CancellationToken ct = default) =>
        await ReadAsync<ComplianceSettings>("compliance", ct) ?? ComplianceSettings.Defaults();

    public Task SaveStaffAsync(IEnumerable<StaffMember> staff, CancellationToken ct = default) => WriteAsync("staff", staff.ToList(), ct);
    public Task SaveVendorsAsync(IEnumerable<Vendor> vendors, CancellationToken ct = default) => WriteAsync("vendors", vendors.ToList(), ct);
    public Task SaveSettingsAsync(AgencySettings settings, CancellationToken ct = default) => WriteAsync("settings", settings, ct);
    public Task SaveComplianceAsync(ComplianceSettings compliance, CancellationToken ct = default) => WriteAsync("compliance", compliance, ct);

    /// <summary>Which lists the database already has.</summary>
    public async Task<IReadOnlySet<string>> ExistingAsync(CancellationToken ct = default)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT Name FROM crm.AppDocument WHERE App = @app", conn);
        cmd.Parameters.AddWithValue("@app", App);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) names.Add(r.GetString(0));
        return names;
    }

    private async Task<T?> ReadAsync<T>(string name, CancellationToken ct)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT Json FROM crm.AppDocument WHERE App = @app AND Name = @name", conn);
        cmd.Parameters.AddWithValue("@app", App);
        cmd.Parameters.AddWithValue("@name", name);
        if (await cmd.ExecuteScalarAsync(ct) is not string json) return default;
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException ex) { throw new IntakeFormatException($"The {name} list in the database couldn't be read ({ex.Message}).", ex); }
    }

    private async Task WriteAsync<T>(string name, T value, CancellationToken ct)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
            UPDATE crm.AppDocument SET Json = @json, UpdatedAt = SYSDATETIMEOFFSET(), UpdatedBy = @who WHERE App = @app AND Name = @name;
            IF @@ROWCOUNT = 0 INSERT crm.AppDocument (App, Name, Json, UpdatedBy) VALUES (@app, @name, @json, @who);
            """, conn);
        cmd.Parameters.AddWithValue("@app", App);
        cmd.Parameters.AddWithValue("@name", name);
        cmd.Parameters.AddWithValue("@json", JsonSerializer.Serialize(value, Json));
        cmd.Parameters.AddWithValue("@who", (object?)user?.DisplayName ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
