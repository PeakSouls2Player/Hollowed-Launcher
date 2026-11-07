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
        if (System.Environment.GetEnvironmentVariable("DSC_DIAG_TWIN_MODE") == "wound") { await WoundCheck(dir, log, Frames, Grab, twins); return; }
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

    // Double-wound shadow-only copies made from the pieces' own GPU data (read back: diagnostic only), cast with the plain material.
    async Task WoundCheck(string dir, System.Text.StringBuilder log, Func<int, Task> Frames, Func<(Image View, Image Window)> Grab, List<MeshInstance3D> layerTwins)
    {
        foreach (var t in layerTwins) { t.Visible = false; ((MeshInstance3D)t.GetParent()).CastShadow = GeometryInstance3D.ShadowCastingSetting.On; }
        await Frames(240);
        var scenario = GetWorld3D().Scenario;
        var made = new List<(Rid Inst, Rid Mesh, MeshInstance3D Piece)>();
        ulong t0 = Time.GetTicksMsec();
        var skip = new Dictionary<string, int>();
        foreach (var hub in _hubs.Values)
        foreach (var piece in hub.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>())
        {
            if (piece.Name == "ShadowTwin" || piece.Mesh is not { } mesh) continue;
            if (piece.CastShadow != GeometryInstance3D.ShadowCastingSetting.On || !piece.IsVisibleInTree()) { skip["cast " + piece.CastShadow + " vis " + piece.IsVisibleInTree()] = skip.GetValueOrDefault("cast " + piece.CastShadow + " vis " + piece.IsVisibleInTree()) + 1; continue; }
            bool allPlain = true;
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
                if (!(piece.GetActiveMaterial(s) is ShaderMaterial { Shader: { } sh } sm && IsPlainMapShader(sh) && !sm.GetShaderParameter("cutout").AsBool())) allPlain = false;
            if (!allPlain) continue;
            var rid = RenderingServer.MeshCreate();
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                var d = RenderingServer.MeshGetSurface(mesh.GetRid(), s);
                var idx = d["index_data"].AsByteArray();
                int count = d["index_count"].AsInt32();
                int stride = count > 0 ? idx.Length / count : 0;
                if (stride != 2 && stride != 4) { skip[$"stride {stride} count {count} len {idx.Length}"] = 1; allPlain = false; break; }
                var both = new byte[idx.Length * 2];
                Buffer.BlockCopy(idx, 0, both, 0, idx.Length);
                for (int tri = 0; tri < count / 3; tri++)
                {
                    int o = tri * 3 * stride, w = idx.Length + o;
                    Buffer.BlockCopy(idx, o, both, w, stride);
                    Buffer.BlockCopy(idx, o + 2 * stride, both, w + stride, stride);
                    Buffer.BlockCopy(idx, o + stride, both, w + 2 * stride, stride);
                }
                d["index_data"] = both; d["index_count"] = count * 2; d["lods"] = new Godot.Collections.Array();
                RenderingServer.MeshAddSurface(rid, d);
            }
            if (!allPlain) { RenderingServer.FreeRid(rid); continue; }
            var inst = RenderingServer.InstanceCreate2(rid, scenario);
            RenderingServer.InstanceSetTransform(inst, piece.GlobalTransform);
            RenderingServer.InstanceGeometrySetCastShadowsSetting(inst, RenderingServer.ShadowCastingSetting.ShadowsOnly);
            RenderingServer.InstanceGeometrySetMaterialOverride(inst, PlainCaster.GetRid());
            made.Add((inst, rid, piece));
        }
        foreach (var (k, v) in skip) log.AppendLine($"skip {k}: {v}");
        log.AppendLine($"wound twins {made.Count}, made in {Time.GetTicksMsec() - t0} ms");
        void Twins(bool on)
        {
            foreach (var (inst, _, piece) in made)
            {
                RenderingServer.InstanceSetVisible(inst, on);
                piece.CastShadow = on ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.On;
            }
        }
        async Task<double> Gpu(int n)
        {
            var vp = GetViewport().GetViewportRid();
            RenderingServer.ViewportSetMeasureRenderTime(vp, true);
            await Frames(10);
            double sum = 0; double last = -1; int got = 0;
            for (int i = 0; i < n; i++) { await Frames(1); double g = RenderingServer.ViewportGetMeasuredRenderTimeGpu(vp); if (g != last) { sum += g; got++; last = g; } }
            return sum / Math.Max(1, got);
        }
        Twins(false);
        await Frames(60);
        Engine.TimeScale = 0;
        await Frames(20);
        var own1 = Grab(); await Frames(10); var own2 = Grab();
        Twins(true); await Frames(20);
        var tw1 = Grab(); await Frames(10); var tw2 = Grab();
        tw1.View.SavePng($"{dir}/wound-view.png"); own1.View.SavePng($"{dir}/own-view.png");
        log.AppendLine("view   " + Diff("own vs own", own1.View, own2.View));
        log.AppendLine("view   " + Diff("wound vs wound", tw1.View, tw2.View));
        log.AppendLine("view   " + Diff("wound vs own", tw1.View, own1.View));
        log.AppendLine("window " + Diff("wound vs own", tw1.Window, own1.Window));
        Engine.TimeScale = 1;
        for (int round = 0; round < 3; round++)
        {
            Twins(false); double own = await Gpu(400);
            Twins(true); double wound = await Gpu(400);
            log.AppendLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"gpu ms/frame (3D view) round {round}: own {own:F3} wound {wound:F3}"));
        }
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
