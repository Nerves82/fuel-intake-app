using FuelIntake.Core.Compliance;
using FuelIntake.Core.Contacts;
using FuelIntake.Core.Model;
using FuelIntake.Core.Storage;

namespace FuelIntake.Desktop.Hosting;

/// <summary>
/// Whichever list source the app ended up with (settings folder or database), for things built before that was known
/// (the client folder store reads the agency settings for folder names and templates).
/// </summary>
internal sealed class ListSourceRef(IListSource initial) : IListSource
{
    public IListSource Target { get; set; } = initial;

    public Task<StaffDirectory> GetStaffAsync(CancellationToken ct = default) => Target.GetStaffAsync(ct);
    public Task<VendorDirectory> GetVendorsAsync(CancellationToken ct = default) => Target.GetVendorsAsync(ct);
    public Task<AgencySettings> GetSettingsAsync(CancellationToken ct = default) => Target.GetSettingsAsync(ct);
    public Task SaveStaffAsync(IEnumerable<StaffMember> staff, CancellationToken ct = default) => Target.SaveStaffAsync(staff, ct);
    public Task SaveVendorsAsync(IEnumerable<Vendor> vendors, CancellationToken ct = default) => Target.SaveVendorsAsync(vendors, ct);
    public Task SaveSettingsAsync(AgencySettings settings, CancellationToken ct = default) => Target.SaveSettingsAsync(settings, ct);
    public Task<ComplianceSettings> GetComplianceAsync(CancellationToken ct = default) => Target.GetComplianceAsync(ct);
    public Task SaveComplianceAsync(ComplianceSettings compliance, CancellationToken ct = default) => Target.SaveComplianceAsync(compliance, ct);
}
