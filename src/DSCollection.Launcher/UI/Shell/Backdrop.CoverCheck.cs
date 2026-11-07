using Godot;

namespace DSCollection.Launcher.UI.Shell;

// DIAGNOSTIC (to be reverted): DSC_DIAG_COVER_CHECK=<folder> compares the window with the backdrop's cover on and off at
// one frozen moment on Home, and times the root view's GPU both ways.
public partial class Backdrop
{
    public static bool DiagCoverOff;

    public static async void CoverCheck(Node any)
    {
        DiagCoverOff = System.Environment.GetEnvironmentVariable("DSC_DIAG_COVER") == "off";
        if (System.Environment.GetEnvironmentVariable("DSC_DIAG_COVER_CHECK") is not { Length: > 0 } dir) return;
        System.IO.Directory.CreateDirectory(dir);
        var log = new System.Text.StringBuilder();
        async Task Frames(int n) { for (int i = 0; i < n; i++) await any.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
        Image Grab() => any.GetTree().Root.GetTexture().GetImage();
        var vp = any.GetTree().Root.GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(vp, true);
        async Task<double> Gpu(int n)
        {
            await Frames(10);
            double sum = 0, last = -1; int got = 0;
            for (int i = 0; i < n; i++) { await Frames(1); double g = RenderingServer.ViewportGetMeasuredRenderTimeGpu(vp); if (g != last) { sum += g; got++; last = g; } }
            return sum / Math.Max(1, got);
        }
        await Frames(1500);
        Engine.TimeScale = 0;
        await Frames(20);
        DiagCoverOff = false; await Frames(10); var on1 = Grab(); await Frames(10); var on2 = Grab();
        DiagCoverOff = true; await Frames(10); var off1 = Grab(); await Frames(10); var off2 = Grab();
        log.AppendLine($"cover_on now {Probe(any)}"); DiagCoverOff = false; await Frames(5); log.AppendLine($"cover_on after enabling {Probe(any)}");
        on1.SavePng($"{dir}/cover-on.png"); off1.SavePng($"{dir}/cover-off.png");
        log.AppendLine(Diff("on vs on", on1, on2));
        log.AppendLine(Diff("off vs off", off1, off2));
        log.AppendLine(Diff("on vs off", on1, off1));
        Engine.TimeScale = 1;
        async Task<double> Fps(int n) { await Frames(30); ulong t = Time.GetTicksUsec(); await Frames(n); return n / ((Time.GetTicksUsec() - t) / 1e6); }
        for (int round = 0; round < 4; round++)
        {
            DiagCoverOff = true; double off = await Fps(1200);
            DiagCoverOff = false; double on = await Fps(1200);
            log.AppendLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"fps round {round}: cover off {off:F1} ({1000 / off:F3} ms) on {on:F1} ({1000 / on:F3} ms) focused {DisplayServer.WindowIsFocused()}"));
        }
        System.IO.File.WriteAllText($"{dir}/diff.txt", log.ToString());
        any.GetTree().Quit();
    }

    static string Probe(Node any)
    {
        var b = any.GetTree().Root.FindChildren("*", "", true, false).OfType<Backdrop>().FirstOrDefault();
        if (b == null) return "no backdrop";
        return string.Join(" | ", b._layers.GetChildren().OfType<ColorRect>().Select(l => l.Material is ShaderMaterial m ? $"on={m.GetShaderParameter("cover_on")} rect={m.GetShaderParameter("cover_rect")} texel={m.GetShaderParameter("cover_texel")}" : "no mat")) + $" cover={(b._cover == null ? "null" : b._cover.Name + " vis " + b._cover.IsVisibleInTree() + " opaque " + Opaque(b._cover) + " tex " + b._coverTexture?.GetSize())}";
    }

    static string Diff(string what, Image a, Image b)
    {
        a.Convert(Image.Format.Rgba8); b.Convert(Image.Format.Rgba8);
        byte[] x = a.GetData(), y = b.GetData();
        double[] sum = new double[4]; int max = 0; long differing = 0;
        for (int i = 0; i < x.Length; i += 4)
        {
            bool any = false;
            for (int c = 0; c < 4; c++) { int d = Math.Abs(x[i + c] - y[i + c]); sum[c] += d; if (d > max) max = d; if (d > 0) any = true; }
            if (any) differing++;
        }
        long px = x.Length / 4;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{what}: mean abs R {sum[0] / px:F5} G {sum[1] / px:F5} B {sum[2] / px:F5}, max {max}, pixels differing {differing} of {px}");
    }
}
