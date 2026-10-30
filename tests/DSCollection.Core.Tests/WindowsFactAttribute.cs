using Xunit;

namespace DSCollection.Core.Tests;

/// <summary>A [Fact] that runs on Windows only: elsewhere it is skipped (file sharing and processes behave differently).</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Windows-only: relies on Windows file sharing";
    }
}
