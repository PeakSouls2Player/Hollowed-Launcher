using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// Off-screen screenshot runs shut real controllers out at one place (UI\Shell\Pad\PadGate.cs): a pad in a game beside
/// the run opened Search (View, R3) and went back to Home (B) in two of three DSR shots on 11-16. The launcher is a Godot
/// project these tests cannot run, so its source is checked: every direct pad poll goes through the gate, the gate drops
/// pad events first and erases pad bindings, and a screenshot run without a pad script shuts it.
/// </summary>
public class PadGateSourceTests
{
    static string LauncherDir([CallerFilePath] string here = "")
    {
        for (var d = new DirectoryInfo(Path.GetDirectoryName(here)!); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "src", "DSCollection.Launcher", "UI")))
                return Path.Combine(d.FullName, "src", "DSCollection.Launcher");
        throw new DirectoryNotFoundException("src/DSCollection.Launcher");
    }

    static readonly Regex DirectPoll = new(@"\bInput\.(GetJoyAxis|IsJoyButtonPressed|GetJoyVibrationStrength|GetJoyVibrationDuration)\s*\(", RegexOptions.Compiled);

    [Fact]
    public void Launcher_code_polls_pads_only_through_the_gate()
    {
        var offenders = Directory.EnumerateFiles(LauncherDir(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith("PadGate.cs", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => DirectPoll.IsMatch(x.line))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();
        Assert.True(offenders.Count == 0, "Direct pad polling outside PadGate:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_gate_drops_pad_events_first_and_erases_pad_bindings()
    {
        string gate = File.ReadAllText(Path.Combine(LauncherDir(), "UI", "Shell", "Pad", "PadGate.cs"));
        // Events: handled in _Input by a node kept last under the root window (Godot calls _Input on the last node first).
        Assert.Matches(@"override void _Input\(InputEvent e\)\s*\{\s*if \(Drops\(e\)\) GetViewport\(\)\.SetInputAsHandled\(\);", gate);
        Assert.Contains("parent.MoveChild(this, -1)", gate);
        Assert.Matches(@"Drops\(InputEvent e\) => Shut && e is InputEventJoypadButton or InputEventJoypadMotion", gate);
        // Actions: pad bindings erased at once and again later.
        Assert.Contains("InputMap.ActionEraseEvent", gate);
        Assert.Matches(@"_sinceErase \+= delta\) >= 1\) \{[^}]*EraseBindings\(\)", gate);
    }

    [Fact]
    public void A_screenshot_run_without_a_pad_script_shuts_the_gate()
    {
        string root = File.ReadAllText(Path.Combine(LauncherDir(), "UI", "LauncherRoot.cs"));
        Assert.Matches(@"DSC_SCREENSHOT""\) is \{ Length: > 0 \} shot\)[\s\S]{0,600}DSC_PAD_SCRIPT""\) is not \{ Length: > 0 \}\)\s*Shell\.Pad\.PadGate\.ShutOut\(GetTree\(\)\.Root\);", root);
    }
}
