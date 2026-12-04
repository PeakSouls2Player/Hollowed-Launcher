using DSCollection.Launcher.Model.Models;
using Godot;

namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// Turns <see cref="PartModel"/> data into Godot meshes and materials. Textures are decoded once and shared by
/// the character view and the item icons.
/// </summary>
public sealed partial class PartMeshes
{
    // DS3 draws skin, hair and eyes from grey textures tinted by the character's colours (Appearance). The game's
    // shader brightens them somewhat; this factor matches its default look on our lighting.
    const float TintGain = 1.35f;
    // Read from loader threads too (Prepare skips what is already uploaded); written on the main thread only.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Texture2D?> _textures = new();

    /// <summary>One ArrayMesh with a surface per mesh, materials set. Null when nothing is visible.</summary>
    /// <param name="onDs3Body">The character stands on DS3's body: skin baked into its armour takes the character's colour (BakedSkin).</param>
    public ArrayMesh? Build(PartModel model, IReadOnlyList<PartMesh> meshes, Appearance? look = null, bool onDs3Body = false)
    {
        look ??= Appearance.Default;
        var own = look.ColorOf(model.Name);
        var mesh = new ArrayMesh();
        foreach (var m in meshes)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = ToVector3(m.Positions);
            arrays[(int)Mesh.ArrayType.Normal] = ToVector3(m.Normals);
            arrays[(int)Mesh.ArrayType.TexUV] = ToVector2(m.Uvs);
            bool tangents = HasTangents(m.Tangents);
            if (tangents) arrays[(int)Mesh.ArrayType.Tangent] = m.Tangents;
            // DS3's FaceGen face (P[ChrCustom_Skin]_SSS_Facegen): the first UV set is FaceGen's texture space (its own
            // normal and reflectance maps, the face's colour map), the second the body's skin atlas, as on the head around
            // it. The vertex colour's alpha is 1 along the edge where the face meets the head.
            bool faceGen = IsFaceGen(model, m.Material);
            if (faceGen)
            {
                arrays[(int)Mesh.ArrayType.TexUV2] = ToVector2(m.LayerUvs ?? m.Uvs);
                if (m.Colors is { } col && col.Length == m.VertexCount * 4) arrays[(int)Mesh.ArrayType.Color] = ToColors(col);
            }
            arrays[(int)Mesh.ArrayType.Index] = m.Indices;
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, Material(model, m.Material, tangents, look.Skin, own, faceGen ? look.FaceMap : null, look.EyeLColor, onDs3Body));
        }
        return mesh.GetSurfaceCount() == 0 ? null : mesh;
    }

    public static Transform3D ToTransform(System.Numerics.Matrix4x4 t) => new(
        new Basis(new Vector3(t.M11, t.M12, t.M13), new Vector3(t.M21, t.M22, t.M23), new Vector3(t.M31, t.M32, t.M33)),
        new Vector3(t.M41, t.M42, t.M43));

    static Color Tint(Rgb c) => new(Math.Min(1f, c.R / 255f * TintGain), Math.Min(1f, c.G / 255f * TintGain), Math.Min(1f, c.B / 255f * TintGain));

    // DS3's skin and hair albedos are mid-dark grey detail (mean about 90/255), not a colour to multiply by. Scale
    // them so that mean grey comes out at the save's colour (in linear light, a little under it for the lighting);
    // a plain multiply left faces muddy brown and hair black.
    const float SkinGrey = 0.10f, HairGrey = 0.093f;
    static Color Calibrated(Rgb c, float grey)
    {
        var linear = new Color(c.R / 255f, c.G / 255f, c.B / 255f).SrgbToLinear() * (0.85f / grey);
        return new Color(linear.R, linear.G, linear.B).LinearToSrgb();
    }

    /// <summary>
    /// Dark hair colours keep their brightness but lose most of their hue, as the game shows them: Karla's 0, 0, 60
    /// is near-black hair with a hint of blue, not navy. Light colours (Irina's 255, 238, 171) keep theirs.
    /// </summary>
    static Rgb DarkHairNeutral(Rgb c)
    {
        float max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255f;
        float grey = (c.R + c.G + c.B) / 3f;
        // Mid and light colours keep their hue: scaled by brightness alone, MIKE's saved light brown (DS2) lost half its
        // colour and drew as grey-white hair and brows.
        float t = Math.Clamp((max - 0.2f) / 0.25f, 0f, 1f);
        float keep = Math.Max(max, t * t * (3 - 2 * t));
        byte Mix(byte v) => (byte)Math.Round(grey + (v - grey) * keep);
        return new Rgb(Mix(c.R), Mix(c.G), Mix(c.B));
    }

    readonly Dictionary<string, float?> _meanGrey = new();

    /// <summary>
    /// A texture's mean luminance in linear light (its opaque texels, sampled on a 32 x 32 grid), between 0.03 and 0.6;
    /// null when it cannot be read.
    /// </summary>
    /// <param name="keepAlpha">Whether the albedo is drawn with its alpha: the texture drawn is the one measured, not a second copy.</param>
    float? MeanGrey(PartModel model, string name, bool keepAlpha = true)
    {
        string key = model.Name + "/" + name;
        if (_meanGrey.TryGetValue(key, out var known)) return known;
        // Measured off the main thread by Prepare (from the same decoded image the texture is made of): no GPU read-back.
        if (_preparedGrey.TryRemove(key, out var prepared))
        {
            Texture(model, name, normalMap: false, keepAlpha: keepAlpha);
            return _meanGrey[key] = prepared;
        }
        return _meanGrey[key] = MeanGreyOf(Texture(model, name, normalMap: false, keepAlpha: keepAlpha)?.GetImage(), () => new Image());
    }

    /// <param name="fresh">An empty Image to measure on (off the main thread: one made there, see <see cref="TakeBlank"/>); null: not measured.</param>
    static float? MeanGreyOf(Image? image, Func<Image?> fresh)
    {
        float? mean = null;
        if (image != null && image.GetWidth() > 0 && fresh() is { } copy)
        {
            copy.CopyFrom(image);
            // Down to a small mip first: decompressing a 2048 x 2048 BC7 face on the main thread held a figure back seconds.
            while (copy.GetWidth() > 64 && copy.HasMipmaps()) copy.ShrinkX2();
            if (copy.IsCompressed()) copy.Decompress();
            copy.ClearMipmaps();
            copy.Resize(32, 32, Image.Interpolation.Bilinear);
            double sum = 0;
            int n = 0;
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++)
                {
                    var c = copy.GetPixel(x, y);
                    if (c.A < 0.5f) continue;
                    var l = c.SrgbToLinear();
                    sum += 0.2126 * l.R + 0.7152 * l.G + 0.0722 * l.B;
                    n++;
                }
            if (n > 0) mean = Math.Clamp((float)(sum / n), 0.03f, 0.6f);
        }
        return mean;
    }

    const float OldSkinChroma = 0.5f;

    /// <summary>DS1's gear materials (P_Metal[DSB], P_DullLeather[DSB]_Edge...): not DS3's [ARSN], DS2's FRPG2 paths, DSR's
    /// skin and hair (Ps_), fire, or map pieces.</summary>
    static bool IsDs1Gear(string mtd)
    {
        string name = mtd[(mtd.LastIndexOfAny(['\\', '/']) + 1)..];
        return name.StartsWith("P_", StringComparison.OrdinalIgnoreCase) && name.Contains("[D", StringComparison.OrdinalIgnoreCase)
               && !name.Contains("ARSN", StringComparison.OrdinalIgnoreCase) && !mtd.Contains("FRPG2", StringComparison.OrdinalIgnoreCase)
               && !name.Contains("Fire", StringComparison.OrdinalIgnoreCase);
    }

    readonly Dictionary<string, bool> _glossInNormal = new();

    /// <summary>
    /// DS3 keeps each texel's gloss in its normal map's blue channel (red and green are the normal; the parts ship no _s:
    /// their materials name FC_M_0000_s, BD_M_1950_s ... that do not exist). FC_M_0000_n's blue averages 46/255, the female
    /// body's real _s 47/255; the Knight's armour runs dark on cloth and bright on steel. Without it every DS3 surface took one
    /// gloss: skin, cloth and metal the same even sheen, the "clay" look. The raw normal map when its blue reads as gloss (a
    /// dark mean); a map whose blue is the normal's Z (near white: other games' and ports' maps) is not used.
    /// </summary>
    Texture2D? NormalGloss(PartModel model, PartMaterial? info)
    {
        if (info?.Normal is not string n) return null;
        string mtd = info.Mtd ?? "";
        if (!mtd.Contains("ARSN", StringComparison.OrdinalIgnoreCase) && !mtd.Contains("ChrCustom", StringComparison.OrdinalIgnoreCase)) return null;
        string key = model.Name + "/" + n;
        if (!_glossInNormal.TryGetValue(key, out bool ok))
        {
            ok = false;
            if (Texture(model, n, normalMap: false)?.GetImage() is { } image && image.GetWidth() > 0)
            {
                var copy = new Image();
                copy.CopyFrom(image);
                while (copy.GetWidth() > 64 && copy.HasMipmaps()) copy.ShrinkX2();
                if (copy.IsCompressed()) copy.Decompress();
                copy.ClearMipmaps();
                copy.Resize(16, 16, Image.Interpolation.Bilinear);
                float blue = 0;
                for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) blue += copy.GetPixel(x, y).B;
                ok = blue / 256f < 0.5f;
            }
            _glossInNormal[key] = ok;
        }
        return ok ? Texture(model, n, normalMap: false) : null;
    }

    /// <summary>DS2's own gear materials (P[Ibl][DSB], P[Cloth][Ibl]_Alp_1bit, W[Ibl][DSB]): not DS3's [ARSN] ports, not skin, hair or eyes.</summary>
    static bool IsDs2Gear(string mtd)
    {
        string name = mtd[(mtd.LastIndexOfAny(['\\', '/']) + 1)..];
        return (name.StartsWith("P[", StringComparison.OrdinalIgnoreCase) || name.StartsWith("W[", StringComparison.OrdinalIgnoreCase))
               && !name.Contains("ARSN", StringComparison.OrdinalIgnoreCase) && !name.Contains("Fire", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>How glossy a DS1 gear material is where its map gives no gloss: metal polished, leather a soft sheen, cloth matte.</summary>
    static float Ds1Gloss(string mtd) =>
        mtd.Contains("Metal", StringComparison.OrdinalIgnoreCase) ? 0.55f
        : mtd.Contains("Leather", StringComparison.OrdinalIgnoreCase) && !mtd.Contains("DullLeather", StringComparison.OrdinalIgnoreCase) ? 0.3f
        : 0.15f;

    /// <summary>What a material's MTD says it draws, and whether its albedo's alpha is used (a cut-out or a veil).</summary>
    static (bool Custom, bool Skin, bool Hair, bool Eye, bool Cutout, bool Veil) KindsOf(string mtd)
    {
        // DS3's character-creation materials (ChrCustom_*) are grey and take the character's colours; DS2's
        // (Human[Skin], [Hair]) are already coloured.
        bool custom = mtd.Contains("ChrCustom_", StringComparison.OrdinalIgnoreCase);
        // DS2's stock head is NPCFace[...], DSR's bare body Ps_Body[...]: skin too, not metal.
        // DS2's player FaceGen face is Face[Ibl][DSB][M] (Ds2FaceGen).
        bool skin = mtd.Contains("Skin", StringComparison.OrdinalIgnoreCase) || mtd.Contains("NPCFace", StringComparison.OrdinalIgnoreCase)
                    || mtd.Contains("Face[", StringComparison.OrdinalIgnoreCase)
                    || mtd.Contains("Ps_Body", StringComparison.OrdinalIgnoreCase) || mtd.Contains("Ps_FaceGen", StringComparison.OrdinalIgnoreCase);
        // DSR's hair (Ps_Hair[D], Ps_Hair[DS]_Alp) too: not taken for hair, it drew untinted, as white strands.
        bool dsrHair = IsDsrHair(mtd);
        bool hair = mtd.Contains("Hair]", StringComparison.OrdinalIgnoreCase) || dsrHair;
        // DSR's FaceGen eyes (Ps_Eye[DS]) as DS3's: the iris in the albedo's alpha, tinted with the save's eye colour.
        bool eye = mtd.Contains("Eye]", StringComparison.OrdinalIgnoreCase) || mtd.Contains("Ps_Eye[", StringComparison.OrdinalIgnoreCase);
        // DS3's albedo alpha is a cut-out mask; DS1's and DS2's is only a cut-out in alpha materials (their
        // metal, cloth and glowing parts keep other data there), DSR's hair included (Ps_Hair[DS]_Alp is cut, Ps_Hair[D] not).
        bool cutout = custom || hair && !dsrHair || eye || mtd.Contains("ARSN", StringComparison.OrdinalIgnoreCase)
                      || mtd.Contains("Alp", StringComparison.OrdinalIgnoreCase) || mtd.Contains("Edge", StringComparison.OrdinalIgnoreCase)
                      || mtd.Contains("decal", StringComparison.OrdinalIgnoreCase);
        // Veils (the Dancer's, c5270[Veil]) are sheer cloth: the albedo's alpha is their opacity.
        bool veil = mtd.Contains("[Veil]", StringComparison.OrdinalIgnoreCase);
        return (custom, skin, hair, eye, cutout, veil);
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _portAlpha = new();

    /// <summary>
    /// A DS2 diffuse under a DS3 cut-out material whose alpha is DS2's own data, not a mask (<see cref="AlbedoAlpha.IsPortData"/>):
    /// drawn solid. Cut, Bonfire Collection's Smelter Sword and Puzzling Stone Sword ports were dark specks.
    /// </summary>
    bool PortAlpha(PartModel model, string albedo, string mtd) => _portAlpha.GetOrAdd(model.Name + "/" + albedo,
        _ => AlbedoAlpha.IsPortData(mtd, albedo, model.Textures.TryGetValue(albedo, out var dds) ? dds : null));

    /// <summary>DS2's FaceGen brows (fg_4xxx), beards (fg_5xxx) and hairstyles (fg_70NN): grey cards tinted with the save's colours.</summary>
    static bool IsDs2FaceHair(string model) =>
        model.Length > 4 && model.StartsWith("FG_", StringComparison.OrdinalIgnoreCase) && model[3] is '4' or '5' or '7' && char.IsDigit(model[4]);

    /// <summary>DSR's hair materials (Ps_Hair[D], Ps_Hair[DS]_Alp): a grey albedo the game tints with the save's hair colour.</summary>
    static bool IsDsrHair(string mtd) => mtd.Contains("Ps_Hair[", StringComparison.OrdinalIgnoreCase);

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Image?> _decoded = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, float?> _preparedGrey = new();

    static string TextureKey(PartModel model, string name, bool normalMap, bool keepAlpha, string? padBy = null) =>
        model.Name + "/" + name + (normalMap ? "#n" : "") + (keepAlpha ? "#c" : "") + (padBy != null ? "#p" + padBy : "");

    /// <summary>
    /// The albedo whose cut-out padding a material's reflectance map is evened under (<see cref="PadOutside"/>): its own,
    /// when both maps share the UVs (no tiling).
    /// </summary>
    static string? PadAlbedo(PartModel model, PartMaterial? info) =>
        info?.Albedo is string a && info.TilingOf(0) == info.TilingOf(4) && model.Textures.ContainsKey(a) ? a : null;

    /// <summary>
    /// Off the main thread: decodes the textures <see cref="Build"/> will ask for (DDS read, cut-outs decompressed,
    /// normal maps converted, mipmaps) and measures the grey of the colour-taking albedos, so Build on the main thread
    /// only uploads them. The same images and values as Build makes itself; a texture not prepared is still made there.
    /// No Godot object is created here: creating Images on pool threads crashed the launcher natively (CodexPage), so
    /// the work is done in place on blank Images made on the main thread (<see cref="RefillBlanks"/>); when they run
    /// out, the rest is left to the main thread.
    /// </summary>
    public void Prepare(IEnumerable<(PartModel Model, IReadOnlyList<PartMesh> Meshes)> parts)
    {
        foreach (var (model, meshes) in parts)
            foreach (var m in meshes)
            {
                var info = m.Material < model.Materials.Count ? model.Materials[m.Material] : null;
                if (info == null) continue;
                var (custom, skin, hair, eye, cutout, veil) = KindsOf(info.Mtd ?? "");
                if (cutout && info.Albedo is string pa && PortAlpha(model, pa, info.Mtd ?? "")) cutout = false;
                if (info.Albedo is string a)
                {
                    bool keep = eye && custom || cutout || veil;
                    var image = Decoded(model, a, normalMap: false, keepAlpha: keep);
                    if ((custom && keep || hair && IsDsrHair(info.Mtd ?? "")) && image != null && !_preparedGrey.ContainsKey(model.Name + "/" + a) && TakeBlank() is { } blank)
                        _preparedGrey.TryAdd(model.Name + "/" + a, MeanGreyOf(image, () => blank));
                }
                if (!hair && !eye && info.Reflectance is string r) Decoded(model, r, normalMap: false, keepAlpha: false, skin ? null : PadAlbedo(model, info));
                if (info.Shininess is string g) Decoded(model, g, normalMap: false, keepAlpha: false);
                if (info.Normal is string n && HasTangents(m.Tangents)) Decoded(model, n, normalMap: true, keepAlpha: false);
            }
    }

    Image? Decoded(PartModel model, string name, bool normalMap, bool keepAlpha, string? padBy = null)
    {
        string key = TextureKey(model, name, normalMap, keepAlpha, padBy);
        // Already on the GPU (shown before): nothing to do; Texture takes it from its cache.
        if (_textures.ContainsKey(key)) return null;
        if (_decoded.TryGetValue(key, out var done)) return done;
        if (!model.Textures.TryGetValue(name, out var dds)) return null;
        if (TakeBlank() is not { } blank) return null;   // none left: the main thread decodes it when it is shown
        var image = Decode(key, dds, normalMap, keepAlpha, blank, PadMask(model, padBy));
        // Bounded: images nobody took (a newer model shown first, a preload never opened) do not pile up.
        long size = image?.GetDataSize() ?? 0;
        if (Interlocked.Add(ref _decodedBytes, size) > MaxDecodedBytes || _decoded.Count > 96)
        {
            _decoded.Clear();
            Interlocked.Exchange(ref _decodedBytes, size);
        }
        _decoded[key] = image;
        return image;
    }

    long _decodedBytes;
    const long MaxDecodedBytes = 192L << 20;

    static readonly System.Collections.Concurrent.ConcurrentQueue<Image> Blanks = new();
    const int BlankCount = 64;

    static Image? TakeBlank() => Blanks.TryDequeue(out var image) ? image : null;

    /// <summary>Tops up the blank Images that <see cref="Prepare"/> decodes into. Main thread only (it creates them).</summary>
    public static void RefillBlanks()
    {
        while (Blanks.Count < BlankCount) Blanks.Enqueue(new Image());
    }

    static bool IsFaceGen(PartModel model, int materialIndex) =>
        materialIndex < model.Materials.Count && model.Materials[materialIndex].Mtd.Contains("_Facegen", StringComparison.OrdinalIgnoreCase);

    // A face map per look, made into a texture once (keyed by the array the assembler made for it).
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], Texture2D> _faceMaps = new();

    Texture2D? FaceMapTexture(byte[]? map)
    {
        if (map == null) return null;
        if (_faceMaps.TryGetValue(map, out var known)) return known;
        int size = (int)Math.Round(Math.Sqrt(map.Length / 3));
        if (size * size * 3 != map.Length) return null;
        var image = Image.CreateFromData(size, size, false, Image.Format.Rgb8, map);
        image.GenerateMipmaps();
        var tex = ImageTexture.CreateFromImage(image);
        _faceMaps.AddOrUpdate(map, tex);
        return tex;
    }

    /// <param name="eyeColor">The look's eye colour, for eyes in a part that is not named as an eye (DSR's FaceGen head).</param>
    Material Material(PartModel model, int materialIndex, bool tangents, Rgb skinColor, Rgb? ownColor, byte[]? faceMap = null, Rgb? eyeColor = null, bool onDs3Body = false)
    {
        var info = materialIndex < model.Materials.Count ? model.Materials[materialIndex] : null;
        var mat = new StandardMaterial3D
        {
            Roughness = 0.62f,
            Metallic = 0.0f,
            MetallicSpecular = 0.55f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        };
        string mtd = info?.Mtd ?? "";
        var (custom, skin, hair, eye, cutout, veil) = KindsOf(mtd);
        if (cutout && info?.Albedo is string pa && PortAlpha(model, pa, mtd)) cutout = false;
        // DS2's own brows, beards and hair (Ds2FaceGen: fg_4xxx, fg_5xxx, fg_70NN) take the save's colours as DSR's hair does.
        bool ds2FaceHair = IsDs2FaceHair(model.Name);
        if (ds2FaceHair) { hair = true; cutout = true; skin = false; }
        // Bare skin baked into ported armour (BakedSkin): drawn as DS3 draws its own skin, the texture's luminance as grey
        // detail times the save's colour calibrated on that grey's mean, so what is left of it meets the face and body as one skin.
        float? bakedGrey = !custom && !hair && !eye && info?.Albedo is string baked && BakedSkin.IsAlbedo(baked, onDs3Body)
            ? MeanGrey(model, baked, keepAlpha: cutout || veil) : null;
        if (bakedGrey != null) skin = true;
        // Calibrated against the albedo's own mean grey where it can be measured: women's skin and many hair cards are
        // far lighter than the 90/255 the constants assume, and an 8.5x lift turned Karla's and Irina's skin chalk
        // white and Karla's near-black (0, 0, 60) hair a vivid blue.
        bool dsrHair = hair && (IsDsrHair(mtd) || ds2FaceHair);
        float Grey(float fallback) => (custom || dsrHair) && info?.Albedo is string g ? MeanGrey(model, g, keepAlpha: custom || cutout) ?? fallback : fallback;
        // DSR's hair takes the save's hair colour as DS3's does (its albedo is grey too); without a look it stays as drawn.
        var tint = bakedGrey is { } bg ? Calibrated(skinColor, bg)
            : dsrHair && ownColor is { } dh ? Calibrated(DarkHairNeutral(dh), Grey(HairGrey))
            // DS2's own eyes (fg_3001) take the save's eye colour, as DS3's and DSR's do.
            : eye && !custom && model.Name.StartsWith("FG_3", StringComparison.OrdinalIgnoreCase) && ownColor is { } d2e ? Tint(d2e)
            : !custom ? Colors.White : skin ? Calibrated(skinColor, Grey(SkinGrey))
            : hair && ownColor is { } hc ? Calibrated(DarkHairNeutral(hc), Grey(HairGrey)) : eye && ownColor is { } oc ? Tint(oc) : Colors.White;
        // DS3's eyes (ChrCustom_Eye): the albedo's alpha is the iris mask (about 5% of the texture), not a cut-out.
        // Cut at 0.5 it removed nearly the whole eyeball, so characters showed empty sockets.
        // DS2's own eyes (fg_3001: Human[Eye]) keep the iris in the albedo's alpha too; drawn half-tinted they read dark grey.
        if (eye && (custom || mtd.Contains("Ps_Eye[", StringComparison.OrdinalIgnoreCase) || model.Name.StartsWith("FG_3", StringComparison.OrdinalIgnoreCase))
            && info?.Albedo is string eyeAlbedo
            && Texture(model, eyeAlbedo, normalMap: false, keepAlpha: true) is { } eyeTex)
            return Tagged(EyeMaterial(eyeTex, custom ? tint : Tint(ownColor ?? eyeColor ?? new Rgb(70, 70, 70))), "eye");
        var albedo = info?.Albedo is string a ? Texture(model, a, normalMap: false, keepAlpha: cutout || veil) : null;
        if (albedo != null)
        {
            mat.AlbedoTexture = albedo;
            // Eyes keep their whites: only the iris takes the colour, so tint them halfway.
            mat.AlbedoColor = eye ? Colors.White.Lerp(tint, 0.5f) : tint;
            if (veil)
            {
                mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
                mat.DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled;
            }
            else if (cutout)
            {
                mat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                // Hair cards fade out at the tips; a lower cut keeps them full.
                // DS1's fringed cloth (_Edge) too: cut at half, its frayed hem broke into specks with skin showing through.
                mat.AlphaScissorThreshold = hair || IsDs1Gear(mtd) && mtd.Contains("_Edge", StringComparison.OrdinalIgnoreCase) ? 0.3f : 0.5f;
                mat.AlphaAntialiasingMode = BaseMaterial3D.AlphaAntiAliasing.AlphaToCoverage;
                if (hair)
                {
                    // Hair as the game draws it: solid where the cards are dense, the strands' fading tips blended over
                    // what is behind (a depth pre-pass keeps the solid part sorted). Cut at a threshold, the tips read
                    // as hard, stringy clumps.
                    mat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
                    mat.AlphaAntialiasingMode = BaseMaterial3D.AlphaAntiAliasing.Off;
                }
            }
        }
        else mat.AlbedoColor = skin ? Tint(skinColor) * 0.8f : hair ? new Color("2b2420") : new Color("6b6457");
        if (hair)
        {
            // Hair cards are thin and many, drawn both sides: a white specular on them caught the stage's rim light from behind
            // as cold blue-white streaks along every strand edge (DS3's dark hair worst). A low, rough sheen keeps the hair's
            // own colour.
            mat.Roughness = 0.9f;
            mat.MetallicSpecular = 0.08f;
        }
        if (skin)
        {
            // Subsurface scattering is off in transparent viewports (the stage is one), so fake the soft light
            // through skin with a faint back-light and a little rim.
            mat.Roughness = 0.7f;
            mat.BacklightEnabled = true;
            mat.Backlight = new Color(0.16f, 0.1f, 0.08f);
            mat.RimEnabled = true;
            mat.Rim = 0.2f;
            mat.RimTint = 0.5f;
        }
        // The normal map before skin leaves for the lit shader, which takes it from here: set after, every skin (DS1's,
        // DS2's and DS3's) drew without one, flat and waxy.
        if (tangents && info?.Normal is string n && Texture(model, n, normalMap: true) is { } normal)
        {
            mat.NormalEnabled = true;
            mat.NormalTexture = normal;
            mat.NormalScale = 1f;
        }
        // Skin in the lit shader (below), with its own reflectance and gloss maps when it has them.
        if (skin && !eye && !hair && !veil && albedo != null)
        {
            // Baked skin takes skin's own specular (F0 0.028, a soft sheen): DS2's _s map (specular in red, gloss in green)
            // read as a colour lit the neck pinker and glossier than the face beside it.
            var skinRefl = bakedGrey == null && info?.Reflectance is string sr ? Texture(model, sr, normalMap: false) : null;
            var skinGloss = bakedGrey == null && info?.Shininess is string sg ? Texture(model, sg, normalMap: false) : null;
            bool skinGlossInNormal = false;
            if (skinGloss == null && bakedGrey == null && custom && NormalGloss(model, info) is { } sn) { skinGloss = sn; skinGlossInNormal = true; }
            bool oldSpecular = mtd.Contains("FRPG2", StringComparison.OrdinalIgnoreCase) || !custom;
            // A second normal map on the second UV set (DSR's FaceGen head: the atlas's toward the scalp), blended by vertex alpha.
            var normal2 = tangents && info?.Normal2 is string n2 ? Texture(model, n2, normalMap: true) : null;
            var lit = LitMaterial(mat, skinRefl, skinGloss, skin: true, ds2Specular: oldSpecular, normal2);
            if (skinGlossInNormal) lit.SetShaderParameter("gloss_channel", 2);
            if (bakedGrey != null) lit.SetShaderParameter("albedo_grey", true);
            // The old games' own skin textures (DSR's body and FaceGen head, DS2's) are far more saturated than the games show
            // them: DSR's body drew at r/g 1.85, b/g 0.58 in linear light; DS1's own in-game skin (the wiki's Hollow Soldier
            // set) measures 1.49 / 0.71. At 0.6 of their colour DSR's came out at 1.62 / 0.70; at 0.5, there.
            else if (!custom) lit.SetShaderParameter("chroma", OldSkinChroma);
            // The old games' skin specular maps are not a colour: DS2's _s keeps specular in red (gloss in green), DS1's
            // varies by channel. Read as F0 colour, DSR's bare body (bd_m_body_s) glowed red on the chest and hips.
            if (oldSpecular && skinRefl != null) lit.SetShaderParameter("refl_channel", mtd.Contains("FRPG2", StringComparison.OrdinalIgnoreCase) ? 2 : 1);
            if (IsFaceGen(model, materialIndex))
            {
                lit.SetShaderParameter("albedo_uv2", true);
                if (FaceMapTexture(faceMap) is { } fm)
                {
                    lit.SetShaderParameter("has_face_map", true);
                    lit.SetShaderParameter("face_map", fm);
                }
            }
            return Tagged(lit, "skin");
        }
        // DS1's own gear (DSR's P_DullLeather[DSB], P_Leather[DSB], P_Metal[DSB]...): its _s map is a specular level with
        // no gloss in it, and how glossy a surface is comes from its material family. As a metallic map (metallic 0.85,
        // roughness 0.45) Plato's cloth Thief Mask shone like wet polished leather, white streaks down the folds.
        // DS2's own gear (P[Ibl][DSB], P[Cloth][Ibl], W[Ibl][DSB]): its _s map keeps the specular level in red and gloss in
        // green. Taken as a metallic map, MIKE's DS2 robe and hat shone like satin and chrome.
        if (!skin && !hair && !eye && !veil && albedo != null && info?.Emissive == null && IsDs2Gear(mtd))
        {
            var spec2 = info?.Reflectance is string s2 ? Texture(model, s2, normalMap: false, padBy: PadAlbedo(model, info)) : null;
            var lit2 = LitMaterial(mat, spec2, spec2, skin: false, ds2Specular: true, glossDefault: Ds1Gloss(mtd));
            if (spec2 != null)
            {
                lit2.SetShaderParameter("refl_channel", 2);
                lit2.SetShaderParameter("gloss_channel", 1);
                // Cloth rougher than its map says (the game's cloth shader scatters its sheen); leather and metal as mapped.
                lit2.SetShaderParameter("gloss_scale", mtd.Contains("Cloth", StringComparison.OrdinalIgnoreCase) ? 0.5f : 0.8f);
            }
            return lit2;
        }
        if (!skin && !hair && !eye && !veil && albedo != null && info?.Emissive == null && IsDs1Gear(mtd))
        {
            var spec = info?.Reflectance is string s1 ? Texture(model, s1, normalMap: false, padBy: PadAlbedo(model, info)) : null;
            var lit1 = LitMaterial(mat, spec, null, skin: false, ds2Specular: true, glossDefault: Ds1Gloss(mtd));
            if (spec != null) lit1.SetShaderParameter("refl_channel", 1);
            return lit1;
        }
        // Reflectance (_r): FromSoftware's specular colour. Brighter means shinier, so it drives metal and gloss.
        Texture2D? ds3Reflectance = null;
        if (!skin && !hair && !eye && info?.Reflectance is string r && Texture(model, r, normalMap: false, padBy: PadAlbedo(model, info)) is { } refl)
        {
            // DS3's reflectance maps (_r) are the specular colour of a specular workflow: steel is a dark albedo with a
            // bright _r. Drawn below with its own shader; DS1's and DS2's _s keep the metallic mapping here.
            // DS2 pieces ported into DS3 (Bonfire) name theirs <DS2 name>_s_refl: a DS3 reflectance all the same, in the
            // ReflectanceMap slot of a [ARSN] material. Taken by the metallic mapping (metallic 0.85, roughness 0.45) the
            // Gyrm Warrior Boots' cloth trousers shone like wet leather on the DS3 and DSR tabs.
            if (r.EndsWith("_r", StringComparison.OrdinalIgnoreCase)
                || r.EndsWith("_refl", StringComparison.OrdinalIgnoreCase) && mtd.Contains("[ARSN]", StringComparison.OrdinalIgnoreCase)) ds3Reflectance = refl;
            mat.MetallicTexture = refl;
            // DS2's _s keeps specular in red and gloss in green, with blue a constant; the rest are grey.
            mat.MetallicTextureChannel = mtd.Contains("FRPG2", StringComparison.OrdinalIgnoreCase)
                ? BaseMaterial3D.TextureChannel.Red : BaseMaterial3D.TextureChannel.Grayscale;
            // Map stone and wood (M[...] materials) take only a little of it; as metal they look wet and mirrored.
            string mtdName = mtd[(mtd.LastIndexOfAny(['\\', '/']) + 1)..];
            // DS1 names its map materials M_4Stone[DSB], M_2Foliage[DSB]_Edge, M_Tree[D]_Edge and A10_...: taken as armour,
            // Firelink's stone and trees came out mirror-bright with white streaks.
            bool map = mtdName.StartsWith("M[", StringComparison.OrdinalIgnoreCase) || mtdName.StartsWith("GI_M[", StringComparison.OrdinalIgnoreCase)
                       || mtdName.StartsWith("M_", StringComparison.OrdinalIgnoreCase)
                       || mtdName.Length > 3 && mtdName[0] is 'A' or 'a' && char.IsDigit(mtdName[1]) && char.IsDigit(mtdName[2]) && mtdName[3] == '_';
            mat.Metallic = map ? 0.12f : 0.85f;
            mat.Roughness = map ? 0.7f : 0.45f;
        }
        // Glow: the material's emissive map (fire, embers, crystal). DS1's fire materials have none (the game's
        // shader burns them), so they glow faintly from their own albedo.
        // Crystal and glow materials (DS3's crystal lizards C[Crystal], C[ARSN]_em_Glow) glow all over: GlowTexture's
        // lava handling (dropping the map's average) left the Ravenous Crystal Lizard's spikes dull grey. Drawn as
        // they are, the crystals shine.
        if (info?.Emissive is string allOver && (mtd.Contains("Crystal", StringComparison.OrdinalIgnoreCase) || mtd.Contains("Glow", StringComparison.OrdinalIgnoreCase))
            && Texture(model, allOver, normalMap: false) is { } whole)
        {
            mat.EmissionEnabled = true;
            mat.EmissionTexture = whole;
            mat.Emission = Colors.Black;
            mat.EmissionEnergyMultiplier = 1.4f;
        }
        else if (info?.Emissive is string em && GlowTexture(model, em) is { } glow)
        {
            mat.EmissionEnabled = true;
            mat.EmissionTexture = glow;
            // Godot adds the emission colour to the texture (operator Add): black, so only the map glows. White
            // here lit every glowing part solid white (Smelter Demon, Old Demon King, Soul of Cinder).
            mat.Emission = Colors.Black;
            mat.EmissionEnergyMultiplier = 1.6f;
        }
        else if (albedo != null && mtd.Contains("Fire", StringComparison.OrdinalIgnoreCase))
        {
            mat.EmissionEnabled = true;
            mat.EmissionTexture = albedo;
            mat.Emission = new Color(1f, 0.45f, 0.15f);
            // Tint the albedo (multiply); added, the orange flooded the whole part (Quelaag, Ceaseless Discharge).
            mat.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
            mat.EmissionEnergyMultiplier = 0.6f;
        }
        // DS3's specular workflow: the reflectance as specular colour and the gloss map, lit as the game lights them.
        if (ds3Reflectance != null && !mat.EmissionEnabled && !veil && mat.AlbedoTexture != null)
        {
            var gloss = info?.Shininess is string gl ? Texture(model, gl, normalMap: false) : null;
            var inNormal = gloss == null ? NormalGloss(model, info) : null;
            var ds3 = LitMaterial(mat, ds3Reflectance, gloss ?? inNormal, skin: false, ds2Specular: false);
            if (inNormal != null) ds3.SetShaderParameter("gloss_channel", 2);
            // Tiled maps (DS3's chain set: its mail 50 by 40 across the UVs); read once, the mail drew as a few big swirls.
            if (info?.Tiling != null)
            {
                static Vector2 V((float U, float V) t) => new(t.U, t.V);
                ds3.SetShaderParameter("albedo_tile", V(info.TilingOf(0)));
                ds3.SetShaderParameter("normal_tile", V(info.TilingOf(2)));
                ds3.SetShaderParameter("refl_tile", V(info.TilingOf(4)));
                ds3.SetShaderParameter("gloss_tile", V(info.TilingOf(inNormal != null ? 2 : 5)));
            }
            return ds3;
        }
        return Tagged(mat, skin ? "skin" : hair ? "hair" : eye ? "eye" : null);
    }

    /// <summary>
    /// The meta key on character materials saying what they draw: "skin" (face and body skin), "hair" (hair, brows,
    /// beards) or "eye", for code that restyles them after a character is built (a Hollow's skin and eyes).
    /// </summary>
    public const string KindMeta = "dsc_kind";

    /// <summary>What a character material draws (<see cref="KindMeta"/>): "skin", "hair", "eye", or null.</summary>
    public static string? KindOf(Material? material) =>
        material != null && material.HasMeta(KindMeta) ? material.GetMeta(KindMeta).AsString() : null;

    static Material Tagged(Material mat, string? kind)
    {
        if (kind != null) mat.SetMeta(KindMeta, kind);
        return mat;
    }

    static Shader? _eyeShader;

    /// <summary>
    /// A DS3 eye: the albedo as drawn, the iris (the albedo's alpha) tinted with the save's eye colour, a wet gloss
    /// over the whole eye standing in for the cornea. The tint is the "iris_tint" parameter.
    /// </summary>
    static ShaderMaterial EyeMaterial(Texture2D albedo, Color tint)
    {
        var mat = new ShaderMaterial
        {
            Shader = _eyeShader ??= new Shader
            {
                Code = """
                    shader_type spatial;
                    render_mode cull_disabled;
                    uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic;
                    uniform vec4 iris_tint : source_color = vec4(1.0);
                    void fragment() {
                        vec4 a = texture(albedo_tex, UV);
                        float iris = smoothstep(0.05, 0.6, a.a);
                        // Close up (Home's bonfire framing) the gloss read as glass: the cornea's gloss is soft.
                        // The iris in the texture is a dark grey detail map (about 0.1 linear): the game takes its
                        // colour from the tint, so the detail is scaled up around 1 before tinting. Multiplied as it was,
                        // brown eyes came out nearly black.
                        vec3 detail = clamp(a.rgb / 0.1, vec3(0.0), vec3(1.8));
                        ALBEDO = mix(a.rgb, detail * iris_tint.rgb, iris);
                        ROUGHNESS = 0.32;
                        SPECULAR = 0.42;
                        METALLIC = 0.0;
                    }
                    """,
            },
        };
        mat.SetShaderParameter("albedo_tex", albedo);
        mat.SetShaderParameter("iris_tint", tint);
        return mat;
    }

    Texture2D? Texture(PartModel model, string name, bool normalMap, bool keepAlpha = false, string? padBy = null)
    {
        string key = TextureKey(model, name, normalMap, keepAlpha, padBy);
        if (_textures.TryGetValue(key, out var cached)) return cached;
        // Browsing many armor sets would keep every texture on the GPU; start over past two hundred (at five hundred, a run
        // through hundreds of Codex pages grew the launcher past 6 GB and Godot crashed allocating a DDS).
        if (_textures.Count > 200) _textures.Clear();
        var perfSw = System.Diagnostics.Stopwatch.StartNew();
        // Decoded ahead by Prepare (off the main thread) when it could be; otherwise here.
        var image = _decoded.TryRemove(key, out var prepared) ? prepared
            : model.Textures.TryGetValue(name, out var dds) ? Decode(key, dds, normalMap, keepAlpha, new Image(), PadMask(model, padBy)) : null;
        RefillBlanks();
        var tex = image != null ? ImageTexture.CreateFromImage(image) : null;
        _textures[key] = tex;
        if (perfSw.Elapsed.TotalMilliseconds >= 3) PerfProbe.Note($"texture {key} {tex?.GetWidth()}px{(prepared != null ? " (prepared)" : "")}", perfSw.Elapsed.TotalMilliseconds);
        return tex;
    }

    /// <summary>
    /// A DDS made ready for upload in <paramref name="image"/> (an empty Image; off the main thread one made there): decoded,
    /// cut-outs kept, normal maps in Godot's layout, mipmaps. Creates no Godot object, so any thread may call it.
    /// </summary>
    static Image? Decode(string key, byte[] dds, bool normalMap, bool keepAlpha, Image image, byte[]? padBy = null)
    {
        var fitted = FitMips(dds);
        // Uncompressed layouts Godot does not read (BGRA8 sRGB, 5551 ...) go straight to our decoder: tried by Godot
        // first, each one logged an "Unrecognized or unsupported color layout" error before the fallback read it.
        var loaded = DdsFallback.DecodeInto(dds, image) ? Error.Ok : Error.FileUnrecognized;
        if (loaded != Error.Ok) loaded = image.LoadDdsFromBuffer(fitted);
        // Godot can answer Ok with an empty image (a mip chain it does not accept); that is a failure too.
        if (loaded == Error.Ok && image.GetWidth() == 0) loaded = Error.FileCorrupt;
        if (loaded != Error.Ok)
        {
            // Some DDS files end a few bytes short of the size Godot computes for their mip chain; pad and retry.
            var padded = new byte[fitted.Length + 64];
            fitted.CopyTo(padded, 0);
            loaded = image.LoadDdsFromBuffer(padded);
            if (loaded == Error.Ok && image.GetWidth() == 0) loaded = Error.FileCorrupt;
        }
        // Uncompressed layouts Godot does not read (BGRA8 sRGB, 5551 ...): decoded here.
        if (loaded != Error.Ok && DdsFallback.DecodeInto(dds, image)) loaded = Error.Ok;
        if (loaded != Error.Ok) { GD.PushWarning($"Texture {key}: DDS layout not read ({DdsFallback.Describe(dds)})"); return null; }
        // Godot uploads DXT1 as BC1 RGB, dropping its 1-bit alpha on the GPU; cut-outs (Aldia's root cards,
        // DS3 ARSN parts) then draw as full quads. Decompressed, the alpha survives. Only textures that use it. Kept at
        // full size and compressed again with the alpha (BC3: a byte per texel, as the game's own BC1 + alpha is half
        // that): halved to 1024 px as RGBA, armor drew blurry, and full-size RGBA copies ran the launcher out of memory.
        if (keepAlpha && image.GetFormat() == Image.Format.Dxt1 && UsesPunchThrough(fitted))
        {
            image.Decompress();
            image.ClearMipmaps();
            image.Convert(Image.Format.Rgba8);
            image.GenerateMipmaps();
            if (image.Compress(Image.CompressMode.S3Tc, Image.CompressSource.Generic) != Error.Ok)
            {
                // No compressor: the old cap, so memory stays bounded.
                image.Decompress();
                image.ClearMipmaps();
                int w = image.GetWidth(), h = image.GetHeight(), big = Math.Max(w, h);
                if (big > 2048) image.Resize(Math.Max(1, w * 2048 / big), Math.Max(1, h * 2048 / big), Image.Interpolation.Lanczos);
                image.GenerateMipmaps();
            }
        }
        if (!normalMap && padBy != null) PadOutside(image, padBy);
        if (normalMap) ToGodotNormal(image);
        else if (!image.HasMipmaps() && !image.IsCompressed()) image.GenerateMipmaps();
        return image;
    }

    static byte[]? PadMask(PartModel model, string? albedo) =>
        albedo != null && model.Textures.TryGetValue(albedo, out var dds) ? dds : null;

    /// <summary>
    /// A reflectance map evened out where its albedo is cut away (DXT1 punch-through padding): there it takes the mean of
    /// the shown texels. DS1's ported armour (Bonfire Collection's _s_refl maps) keeps a bright blue-grey (0.47) in the
    /// padding round dark islands (0.16); filtered at the islands' edges it drew a cold white line along every seam of
    /// the Xanthous Overcoat's collar and chest, in any light. Maps whose albedo has no padding are left alone.
    /// </summary>
    static void PadOutside(Image image, byte[] albedoDds)
    {
        if (TransparentMask(albedoDds) is not var (mask, mw, mh)) return;
        if (image.IsCompressed()) image.Decompress();
        image.ClearMipmaps();
        image.Convert(Image.Format.Rgba8);
        int w = image.GetWidth(), h = image.GetHeight();
        var data = image.GetData();
        bool Cut(int x, int y) => mask[(long)y * mh / h * mw + (long)x * mw / w];
        long r = 0, g = 0, b = 0, n = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (Cut(x, y)) continue;
                int i = (y * w + x) * 4;
                r += data[i]; g += data[i + 1]; b += data[i + 2]; n++;
            }
        if (n == 0) return;
        byte mr = (byte)(r / n), mg = (byte)(g / n), mb = (byte)(b / n);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!Cut(x, y)) continue;
                int i = (y * w + x) * 4;
                data[i] = mr; data[i + 1] = mg; data[i + 2] = mb;
            }
        image.SetData(w, h, false, Image.Format.Rgba8, data);
        image.GenerateMipmaps();
        // Compressed again (BC1 or BC3): RGBA copies of every reflectance map would cost memory.
        image.Compress(Image.CompressMode.S3Tc, Image.CompressSource.Generic);
    }

    /// <summary>A DXT1 file's top level as a mask of its transparent texels (punch-through), or null when it has none.</summary>
    static (bool[] Mask, int Width, int Height)? TransparentMask(byte[] dds)
    {
        if (!UsesPunchThrough(dds) || System.Text.Encoding.ASCII.GetString(dds, 84, 4) != "DXT1") return null;
        int height = BitConverter.ToInt32(dds, 12), width = BitConverter.ToInt32(dds, 16);
        if (width < 4 || height < 4) return null;
        var mask = new bool[width * height];
        int bw = (width + 3) / 4, bh = (height + 3) / 4;
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                int at = 128 + (by * bw + bx) * 8;
                if (at + 8 > dds.Length) return (mask, width, height);
                if (BitConverter.ToUInt16(dds, at) > BitConverter.ToUInt16(dds, at + 2)) continue;
                uint bits = BitConverter.ToUInt32(dds, at + 4);
                for (int k = 0; k < 16; k++)
                {
                    int x = bx * 4 + (k & 3), y = by * 4 + (k >> 2);
                    if (((bits >> (k * 2)) & 3) == 3 && x < width && y < height) mask[y * width + x] = true;
                }
            }
        return (mask, width, height);
    }

    /// <summary>Whether a DXT1 file's top level has any transparent texels (blocks in 3-colour mode using index 3).</summary>
    static bool UsesPunchThrough(byte[] dds)
    {
        if (dds.Length < 128 || BitConverter.ToUInt32(dds, 0) != 0x20534444) return false;
        int height = BitConverter.ToInt32(dds, 12), width = BitConverter.ToInt32(dds, 16);
        int offset = System.Text.Encoding.ASCII.GetString(dds, 84, 4) == "DX10" ? 148 : 128;
        long blocks = (long)Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4);
        for (long i = 0; i < blocks && offset + i * 8 + 8 <= dds.Length; i++)
        {
            int at = (int)(offset + i * 8);
            if (BitConverter.ToUInt16(dds, at) > BitConverter.ToUInt16(dds, at + 2)) continue;
            uint bits = BitConverter.ToUInt32(dds, at + 4);
            for (int k = 0; k < 16; k++)
                if (((bits >> (k * 2)) & 3) == 3) return true;
        }
        return false;
    }

    readonly Dictionary<string, Texture2D?> _glows = new();

    /// <summary>
    /// A material's emissive map as a glow: only its hot spots, in their own colour. The game's shaders scale these
    /// maps by effect parameters the launcher doesn't have, so lit as-is they wash whole parts out to white (the
    /// Smelter Demon's lava body, the Abyss Watchers). The map's average is taken off, so cracks and embers glow
    /// while the rest stays the albedo; maps bright all over (they need the game's burn parameters) give none.
    /// </summary>
    Texture2D? GlowTexture(PartModel model, string name)
    {
        string key = model.Name + "/" + name;
        if (_glows.TryGetValue(key, out var known)) return known;
        Texture2D? tex = null;
        if (model.Textures.TryGetValue(name, out var dds))
        {
            var image = new Image();
            if (image.LoadDdsFromBuffer(FitMips(dds)) == Error.Ok)
            {
                if (image.IsCompressed()) image.Decompress();
                image.ClearMipmaps();
                image.Convert(Image.Format.Rgba8);
                int w = Math.Min(image.GetWidth(), 256), h = Math.Min(image.GetHeight(), 256);
                image.Resize(w, h, Image.Interpolation.Bilinear);
                float mean = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        mean += image.GetPixel(x, y).Luminance;
                mean /= w * h;
                if (mean < 0.3f)
                {
                    float floor = mean * 0.9f, gain = 1f / Math.Max(0.05f, 1f - floor);
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            var c = image.GetPixel(x, y);
                            float l = c.Luminance, k = l <= floor ? 0 : (l - floor) * gain / Math.Max(l, 1e-4f);
                            image.SetPixel(x, y, new Color(c.R * k, c.G * k, c.B * k));
                        }
                    image.GenerateMipmaps();
                    tex = ImageTexture.CreateFromImage(image);
                }
            }
        }
        return _glows[key] = tex;
    }

    /// <summary>
    /// DSR's (and some DS3) block-compressed textures that are not square stop their mip chain once the short side
    /// reaches 1 pixel; Godot wants it down to 1x1 and rejects the file ("Expected Image data size ... got ... bytes"),
    /// which left those bosses grey. DS2 ships square ones with only 3 levels, which Godot loads as an empty image
    /// (the Giant Lord's head and cloth). The missing tiny levels are filled with the last level's final block.
    /// </summary>
    internal static byte[] FitMips(byte[] dds)
    {
        if (dds.Length < 128 || BitConverter.ToUInt32(dds, 0) != 0x20534444) return dds;
        int height = BitConverter.ToInt32(dds, 12), width = BitConverter.ToInt32(dds, 16), mips = BitConverter.ToInt32(dds, 28);
        if (width <= 0 || height <= 0 || mips <= 1 || (BitConverter.ToUInt32(dds, 80) & 4) == 0) return dds;
        string fourCc = System.Text.Encoding.ASCII.GetString(dds, 84, 4);
        int offset = 128, block;
        if (fourCc == "DX10")
        {
            if (dds.Length < 148 || BitConverter.ToInt32(dds, 140) > 1) return dds;
            uint dxgi = BitConverter.ToUInt32(dds, 128);
            if (dxgi < 70 || dxgi > 99) return dds;
            block = dxgi is >= 70 and <= 72 or >= 79 and <= 81 ? 8 : 16;
            offset = 148;
        }
        else if (fourCc is "DXT1" or "ATI1" or "BC4U") block = 8;
        else if (fourCc is "DXT3" or "DXT5" or "ATI2" or "BC5U") block = 16;
        else return dds;
        long have = 0, want = 0;
        int full = 0;
        for (int w = width, h = height; ; w = Math.Max(1, w / 2), h = Math.Max(1, h / 2))
        {
            long level = (long)Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * block;
            if (full < mips) have += level;
            want += level;
            full++;
            if (w == 1 && h == 1) break;
        }
        if (mips >= full || offset + have > dds.Length) return dds;
        var fitted = new byte[offset + want];
        Array.Copy(dds, fitted, offset + have);
        for (long at = offset + have; at < fitted.Length; at += block)
            Array.Copy(dds, offset + have - block, fitted, at, block);
        BitConverter.GetBytes(full).CopyTo(fitted, 28);
        return fitted;
    }

    /// <summary>
    /// FromSoftware normal maps are DirectX style (green points down); Godot expects OpenGL style. Flip green and
    /// rebuild blue, since some of these maps keep other data there.
    /// </summary>
    static void ToGodotNormal(Image image)
    {
        if (image.IsCompressed()) image.Decompress();
        image.Convert(Image.Format.Rgba8);
        int w = image.GetWidth(), h = image.GetHeight();
        var data = image.GetData();
        int count = Math.Min(w * h * 4, data.Length);
        // DS2 packs its normal maps the DXT5nm way: X in alpha, Y in green, red left at full. Read as RGB they tilt
        // every normal hard sideways (half the body went dark, the face black, grey-white patches on armour).
        bool swizzled = NormalMaps.IsXInAlpha(data.AsSpan(0, count));
        for (int i = 0; i + 3 < count; i += 4)
        {
            if (swizzled) data[i] = data[i + 3];
            float x = data[i] / 127.5f - 1f;
            float y = data[i + 1] / 127.5f - 1f;
            data[i + 1] = (byte)(255 - data[i + 1]);
            float z = MathF.Sqrt(MathF.Max(0f, 1f - x * x - y * y));
            data[i + 2] = (byte)Math.Clamp((int)((z * 0.5f + 0.5f) * 255f), 0, 255);
            data[i + 3] = 255;
        }
        // In place (no new Image: this runs off the main thread too).
        image.SetData(w, h, false, Image.Format.Rgba8, data[..(w * h * 4)]);
        image.GenerateMipmaps();
    }

    static bool HasTangents(float[] t)
    {
        for (int i = 0; i < t.Length; i += 4)
            if (t[i] != 0 || t[i + 1] != 0 || t[i + 2] != 0) return true;
        return false;
    }

    static Vector3[] ToVector3(float[] f)
    {
        var v = new Vector3[f.Length / 3];
        for (int i = 0; i < v.Length; i++) v[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]);
        return v;
    }

    static Vector2[] ToVector2(float[] f)
    {
        var v = new Vector2[f.Length / 2];
        for (int i = 0; i < v.Length; i++) v[i] = new Vector2(f[i * 2], f[i * 2 + 1]);
        return v;
    }
}
