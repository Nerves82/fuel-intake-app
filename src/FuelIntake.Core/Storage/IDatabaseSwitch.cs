namespace FuelIntake.Core.Storage;

/// <summary>Which of NEKCA's two databases the app uses on this computer.</summary>
public enum DatabaseChoice
{
    /// <summary>Real clients.</summary>
    Prod,
    /// <summary>Made-up test clients only.</summary>
    Dev,
}

/// <summary>
/// The DEV / PROD switch in Settings → Database (Steve, Dec 2026: "This flip should be stupid easy to accomplish").
/// Registered by the host when this computer uses a database. Switching saves the choice for this computer only and
/// restarts the app on the other database; nothing is copied or changed in either database.
/// </summary>
public interface IDatabaseSwitch
{
    /// <summary>The database the app is on now.</summary>
    DatabaseChoice Current { get; }

    /// <summary>What switching does, for the confirmation ("Switch to DEV? ...").</summary>
    static string Explain(DatabaseChoice to) => to == DatabaseChoice.Dev
        ? "Fuel Intake restarts on DEV: made-up test clients only, and nothing you do there reaches real clients. " +
          "DEV is marked with an orange DEV badge at the top of every screen. Switch back here at any time."
        : "Fuel Intake restarts on PROD: real clients. You'll sign in with your NEKCA Microsoft account as usual.";

    /// <summary>Saves the choice for this computer and restarts the app. Unsaved changes are saved first.</summary>
    Task SwitchAsync(DatabaseChoice to);
}
