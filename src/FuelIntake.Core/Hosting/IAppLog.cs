namespace FuelIntake.Core.Hosting;

/// <summary>The app's own log file (desktop: %LOCALAPPDATA%\FuelIntake\logs). Never given client details.</summary>
public interface IAppLog
{
    void Write(string message, Exception? ex = null);
}
