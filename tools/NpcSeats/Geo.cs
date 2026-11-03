using System.Numerics;
using SoulsFormats;

/// <summary>Model files, their FLVER bounds, and MSB placements as matrices (FromSoftware space, row vectors).</summary>
static class Geo
{
    static readonly Dictionary<string, (Vector3 Min, Vector3 Max)?> Bounds = new(StringComparer.OrdinalIgnoreCase);

    public static (Vector3 Min, Vector3 Max)? BoundsOf(string? file)
    {
        if (file == null) return null;
        if (Bounds.TryGetValue(file, out var b)) return b;
        try
        {
            byte[]? bytes;
            if (file.EndsWith(".flver.dcx", StringComparison.OrdinalIgnoreCase)) bytes = DCX.Decompress(file).ToArray();
            else if (file.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)) bytes = File.ReadAllBytes(file);
            else
            {
                IBinder bnd = BND4.Is(file) ? BND4.Read(file) : BND3.Read(file);
                bytes = bnd.Files.FirstOrDefault(x => x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase) || x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase))?.Bytes;
            }
            if (bytes is { Length: > 0x40 } && bytes[0] == 'F')
                b = (new Vector3(BitConverter.ToSingle(bytes, 0x28), BitConverter.ToSingle(bytes, 0x2C), BitConverter.ToSingle(bytes, 0x30)),
                     new Vector3(BitConverter.ToSingle(bytes, 0x34), BitConverter.ToSingle(bytes, 0x38), BitConverter.ToSingle(bytes, 0x3C)));
        }
        catch (Exception) { b = null; }
        return Bounds[file] = b;
    }

    public static Matrix4x4 Placement(Vector3 position, Vector3 rotationDegrees, Vector3 scale)
    {
        var r = rotationDegrees * (MathF.PI / 180f);
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationX(r.X) * Matrix4x4.CreateRotationZ(r.Z)
               * Matrix4x4.CreateRotationY(r.Y) * Matrix4x4.CreateTranslation(position);
    }

    /// <summary>The MSB rotation (degrees, applied X, Z, then Y; row vectors) of a rotation matrix.</summary>
    public static Vector3 Euler(Matrix4x4 m)
    {
        const float deg = 180f / MathF.PI;
        float z = MathF.Asin(Math.Clamp(m.M12, -1f, 1f));
        float x = MathF.Atan2(-m.M32, m.M22);
        float y = MathF.Atan2(-m.M13, m.M11);
        return new Vector3(x, y, z) * deg;
    }

    /// <summary>The point in the model's own space.</summary>
    public static Vector3 Local(Vector3 world, Matrix4x4 placement) =>
        Matrix4x4.Invert(placement, out var inv) ? Vector3.Transform(world, inv) : world;
}

