using System.Collections;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>msb-fields A.msb B.msb: for each MSB3 part/model kind, every field of the first entry of A and B side by
/// side (reflection, nested objects flattened), flagging the differences: finds defaults our writer leaves wrong.</summary>
public static class MsbFields
{
    public static int Run(string[] args)
    {
        var a = MSB3.Read(args[1]); var b = MSB3.Read(args[2]);
        void Cmp(string kind, object? x, object? y)
        {
            if (x == null || y == null) { Console.WriteLine($"{kind}: missing in {(x == null ? "A" : "B")}"); return; }
            Console.WriteLine($"== {kind}: {Name(x)} vs {Name(y)}");
            var fx = Flatten(x, ""); var fy = Flatten(y, "");
            foreach (var k in fx.Keys.Union(fy.Keys))
            {
                string vx = fx.GetValueOrDefault(k, "-"), vy = fy.GetValueOrDefault(k, "-");
                if (k is "Name" or "ModelName" or "Position" or "Rotation" or "SibPath" or "EntityID" or "CollisionName") continue;
                Console.WriteLine($"  {(vx == vy ? " " : "*")} {k}: {vx} | {vy}");
            }
        }
        Cmp("MapPiece", a.Parts.MapPieces.FirstOrDefault(), b.Parts.MapPieces.FirstOrDefault());
        Cmp("Collision", a.Parts.Collisions.FirstOrDefault(), b.Parts.Collisions.FirstOrDefault());
        Cmp("Object", a.Parts.Objects.FirstOrDefault(), b.Parts.Objects.FirstOrDefault());
        Cmp("Enemy", a.Parts.Enemies.FirstOrDefault(), b.Parts.Enemies.FirstOrDefault());
        Cmp("Player", a.Parts.Players.FirstOrDefault(), b.Parts.Players.FirstOrDefault());
        Cmp("Region.Event", a.Regions.Events.FirstOrDefault(), b.Regions.Events.FirstOrDefault());
        Cmp("Event.ObjAct", a.Events.ObjActs.FirstOrDefault(), b.Events.ObjActs.FirstOrDefault());
        Cmp("Model.MapPiece", a.Models.MapPieces.FirstOrDefault(), b.Models.MapPieces.FirstOrDefault());
        Cmp("Model.Collision", a.Models.Collisions.FirstOrDefault(), b.Models.Collisions.FirstOrDefault());
        return 0;
    }

    static string Name(object o) => o.GetType().GetProperty("Name")?.GetValue(o)?.ToString() ?? "";

    static Dictionary<string, string> Flatten(object o, string prefix, int depth = 0)
    {
        var d = new Dictionary<string, string>();
        foreach (var p in o.GetType().GetProperties().Where(p => p.CanRead && p.GetIndexParameters().Length == 0))
        {
            object? v; try { v = p.GetValue(o); } catch { continue; }
            string k = prefix + p.Name;
            if (v == null) d[k] = "null";
            else if (v is string || v.GetType().IsPrimitive || v.GetType().IsEnum || v is System.Numerics.Vector3 || v is decimal) d[k] = v.ToString()!;
            else if (v is IEnumerable e) d[k] = string.Join(",", e.Cast<object>().Take(8));
            else if (depth < 2 && v.GetType().Namespace == "SoulsFormats") foreach (var kv in Flatten(v, k + ".", depth + 1)) d[kv.Key] = kv.Value;
            else d[k] = v.ToString()!;
        }
        return d;
    }
}
