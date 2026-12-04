namespace FuelIntake.Core.Hosting;

/// <summary>
/// A PDF that's only for printing, not kept with the client (the pages to sign on their own): saved in a temporary
/// folder on this computer (cleared at start-up) and opened to print.
/// </summary>
public interface IPrintFiles
{
    Task OpenAsync(string fileName, byte[] pdf, CancellationToken ct = default);
}
