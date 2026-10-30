namespace DSCollection.Core.Launch;

/// <summary>
/// The last check before a game, me3 or a co-op/server launcher process is started. With <c>DSC_NO_LAUNCH=1</c> (the test
/// assemblies set it in their module initializer) it refuses steam:// URLs and any program outside the temp folder, so a
/// test that reaches a real start fails instead of opening the games on the PC (2026-10-30: a full `dotnet test` of the
/// launcher model opened DS3 and DSR through Classic launches). Stand-in exes that tests write under the temp folder still run.
/// </summary>
public static class LaunchGuard
{
    public const string Variable = "DSC_NO_LAUNCH";

    public static bool Active => Environment.GetEnvironmentVariable(Variable) == "1";

    /// <summary>Throws <see cref="InvalidOperationException"/> (a launch's "could not start") when <paramref name="target"/> may not start.</summary>
    public static void Check(string target)
    {
        if (!Active) return;
        if (target.Contains("://", StringComparison.Ordinal) || !UnderTemp(target))
            throw new InvalidOperationException($"{Variable}=1: not starting {target} (a test reached a real start).");
    }

    static bool UnderTemp(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(temp, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
