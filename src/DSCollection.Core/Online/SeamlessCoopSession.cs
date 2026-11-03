using System.Diagnostics;

namespace DSCollection.Core.Online;

/// <summary>
/// Prepares and starts a Collection co-op session through the player's Seamless Co-op install:
/// writes our password and save extension into its ini, maps the shared character's save to
/// the co-op save, and starts the game through Yui's launcher.
/// </summary>
public sealed class SeamlessCoopSession
{
    /// <summary>Save extension for Collection co-op saves, kept apart from retail .sl2 and Yui's default .co2.</summary>
    public const string SaveExtension = "dscol";

    private const string PasswordSection = "PASSWORD";
    private const string PasswordKey = "cooppassword";
    private const string SaveSection = "SAVE";
    private const string SaveKey = "save_file_extension";

    public SeamlessCoopInstall Install { get; }
    public string Password { get; }

    public SeamlessCoopSession(SeamlessCoopInstall install, string password)
    {
        if (string.IsNullOrWhiteSpace(password) || !password.StartsWith(CollectionPassword.Prefix, StringComparison.Ordinal))
            throw new ArgumentException("Password must come from CollectionPassword.", nameof(password));
        Install = install;
        Password = password;
    }

    /// <summary>
    /// The co-op save that matches a retail save, e.g. DS30000.sl2 -> DS30000.dscol in the same folder.
    /// The launcher's save sync should read and write this file when playing online.
    /// </summary>
    public static string CoopSavePath(string retailSavePath) =>
        Path.ChangeExtension(retailSavePath, SaveExtension);

    /// <summary>Writes our password and save extension into the Seamless Co-op ini.</summary>
    public void Configure()
    {
        var ini = IniFile.Load(Install.SettingsPath);
        ini.Set(PasswordSection, PasswordKey, Password);
        ini.Set(SaveSection, SaveKey, SaveExtension);
        ini.Save(Install.SettingsPath);
    }

    /// <summary>
    /// True only when the ini on disk carries our password and save extension. A blank password
    /// would drop the player into the public Seamless Co-op pool with a modded character.
    /// </summary>
    public bool IsConfigured()
    {
        var ini = IniFile.Load(Install.SettingsPath);
        return ini.Get(PasswordSection, PasswordKey) == Password
            && string.Equals(ini.Get(SaveSection, SaveKey), SaveExtension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Configures, re-checks, then starts the game through Seamless Co-op. Refuses on any mismatch.</summary>
    public Process Launch()
    {
        Configure();
        if (!IsConfigured())
            throw new InvalidOperationException($"Seamless Co-op settings did not save: {Install.SettingsPath}");
        if (!File.Exists(Install.LauncherPath) || !File.Exists(Install.DllPath))
            throw new FileNotFoundException("Seamless Co-op is no longer installed.", Install.LauncherPath);

        DSCollection.Core.Launch.LaunchGuard.Check(Install.LauncherPath);
        DSCollection.Core.Launch.SteamRecord.HealBeforeStart();
        var process = Process.Start(new ProcessStartInfo(Install.LauncherPath)
        {
            WorkingDirectory = Install.GameDirectory,
            UseShellExecute = false,
        });
        return process ?? throw new InvalidOperationException($"Could not start {Install.LauncherPath}");
    }
}
