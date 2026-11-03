namespace DSCollection.Core.Update;

/// <summary>A version like 0.9.0, 0.9.1-beta or 1.0.0-beta.2: numbers compared in order, then a release beats any pre-release of the same numbers, then pre-release labels by part (numbers numerically).</summary>
public sealed class UpdateVersion : IComparable<UpdateVersion>
{
    public IReadOnlyList<int> Numbers { get; }
    public string Pre { get; }
    public string Text { get; }

    UpdateVersion(string text, int[] numbers, string pre) { Text = text; Numbers = numbers; Pre = pre; }

    public static bool TryParse(string? s, out UpdateVersion v)
    {
        v = null!;
        if (string.IsNullOrWhiteSpace(s) || s.Length > 40) return false;
        string core = s, pre = "";
        int dash = s.IndexOf('-');
        if (dash >= 0) { core = s[..dash]; pre = s[(dash + 1)..]; if (pre.Length == 0) return false; }
        var parts = core.Split('.');
        if (parts.Length is < 1 or > 4) return false;
        var nums = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None, null, out nums[i])) return false;
        if (!UpdateFormat.IsValidName(s)) return false;
        v = new UpdateVersion(s, nums, pre);
        return true;
    }

    public static UpdateVersion Parse(string s) => TryParse(s, out var v) ? v : throw new UpdateException($"'{s}' is not a version");

    public int CompareTo(UpdateVersion? o)
    {
        if (o is null) return 1;
        for (int i = 0; i < Math.Max(Numbers.Count, o.Numbers.Count); i++)
        {
            int a = i < Numbers.Count ? Numbers[i] : 0, b = i < o.Numbers.Count ? o.Numbers[i] : 0;
            if (a != b) return a.CompareTo(b);
        }
        if (Pre.Length == 0 || o.Pre.Length == 0) return (Pre.Length == 0 ? 1 : 0) - (o.Pre.Length == 0 ? 1 : 0);
        var x = Pre.Split('.'); var y = o.Pre.Split('.');
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            bool xn = int.TryParse(x[i], out int xi), yn = int.TryParse(y[i], out int yi);
            int c = xn && yn ? xi.CompareTo(yi) : xn ? -1 : yn ? 1 : string.CompareOrdinal(x[i], y[i]);
            if (c != 0) return c;
        }
        return x.Length.CompareTo(y.Length);
    }

    public static int Compare(string a, string b) => Parse(a).CompareTo(Parse(b));
    public override string ToString() => Text;
}
