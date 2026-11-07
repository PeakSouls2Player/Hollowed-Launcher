using Godot;

namespace DSCollection.Launcher.UI.Shell;

// DIAGNOSTIC (to be reverted): DSC_DIAG_TWIN_CHECK=<folder> compares Home with the shadow twins against the pieces casting
// their own shadows, at the same frozen moment (time scale 0), and writes the frames and the differences there.
public partial class BonfireScene
{
    async void ShadowCheck()
    {
        if (System.Environment.GetEnvironmentVariable("DSC_DIAG_TWIN_CHECK") is not { Length: > 0 } dir) return;
        System.IO.Directory.CreateDirectory(dir);
        var log = new System.Text.StringBuilder();
        async Task Frames(int n) { for (int i = 0; i < n; i++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw); }
        (Image View, Image Window) Grab() => (GetViewport().GetTexture().GetImage(), GetTree().Root.GetTexture().GetImage());
        var twins = FindChildren("ShadowTwin", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>().ToList();
        log.AppendLine($"twins {twins.Count}");
        var census = new Dictionary<string, (int Nodes, int Surfaces)>();
        foreach (var hub in _hubs.Values)
        foreach (var mi in hub.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>())
        {
            if (mi.Name == "ShadowTwin" || mi.Mesh == null) continue;
            var kinds = new SortedSet<string>();
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            {
                var m = mi.GetActiveMaterial(s);
                kinds.Add(m switch
                {
                    ShaderMaterial { Shader: { } sh } sm when IsPlainMapShader(sh) => sm.GetShaderParameter("cutout").AsBool() ? "map-cutout" : "map",
                    ShaderMaterial { Shader: { } sh } => (sh.Code.Contains("#define BLEND") ? "blend:" : "") + (IsDoubleSided(sh) ? "ds:" : "cb:") + sh.Code.Split('\n')[1],
                    BaseMaterial3D b => "base:" + b.CullMode + ":" + b.Transparency,
                    null => "null",
                    _ => m.GetType().Name,
                });
            }
            string key = mi.CastShadow + " " + string.Join("+", kinds);
            var v = census.GetValueOrDefault(key);
            census[key] = (v.Nodes + 1, v.Surfaces + mi.Mesh.GetSurfaceCount());
        }
        foreach (var (k, v) in census.OrderByDescending(p => p.Value.Nodes)) log.AppendLine($"census {v.Nodes} nodes {v.Surfaces} surfaces: {k}");
        await Frames(60);
        Engine.TimeScale = 0;
        await Frames(20);
        var a1 = Grab(); await Frames(10); var a2 = Grab();
        foreach (var t in twins) { t.Visible = false; ((MeshInstance3D)t.GetParent()).CastShadow = GeometryInstance3D.ShadowCastingSetting.On; }
        await Frames(20);
        var b1 = Grab(); await Frames(10); var b2 = Grab();
        foreach (var t in twins) { t.Visible = true; ((MeshInstance3D)t.GetParent()).CastShadow = GeometryInstance3D.ShadowCastingSetting.Off; }
        await Frames(20);
        var c1 = Grab();
        a1.View.SavePng($"{dir}/twins-view.png"); b1.View.SavePng($"{dir}/own-view.png");
        a1.Window.SavePng($"{dir}/twins-window.png"); b1.Window.SavePng($"{dir}/own-window.png");
        log.AppendLine("view   " + Diff("twins vs twins (10 frames later)", a1.View, a2.View));
        log.AppendLine("view   " + Diff("own vs own (10 frames later)", b1.View, b2.View));
        log.AppendLine("view   " + Diff("twins vs own", a1.View, b1.View));
        log.AppendLine("view   " + Diff("twins vs twins again", a1.View, c1.View));
        log.AppendLine("window " + Diff("twins vs own", a1.Window, b1.Window));
        log.AppendLine("window " + Diff("twins vs twins (10 frames later)", a1.Window, a2.Window));
        System.IO.File.WriteAllText($"{dir}/diff.txt", log.ToString());
        GetTree().Quit();
    }

    static string Diff(string what, Image a, Image b)
    {
        if (a.GetSize() != b.GetSize()) return $"{what}: sizes differ";
        a.Convert(Image.Format.Rgba8); b.Convert(Image.Format.Rgba8);
        byte[] x = a.GetData(), y = b.GetData();
        double[] sum = new double[4]; int max = 0; long differing = 0;
        for (int i = 0; i < x.Length; i += 4)
        {
            bool any = false;
            for (int c = 0; c < 4; c++)
            {
                int d = Math.Abs(x[i + c] - y[i + c]);
                sum[c] += d; if (d > max) max = d; if (d > 0) any = true;
            }
            if (any) differing++;
        }
        long px = x.Length / 4;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{what}: mean abs R {sum[0] / px:F5} G {sum[1] / px:F5} B {sum[2] / px:F5} A {sum[3] / px:F5}, max {max}, pixels differing {differing} of {px}");
    }
}
