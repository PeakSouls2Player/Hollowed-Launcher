using SoulsFormats;

namespace Lordran.Tools.Commands;

/// <summary>tae-dump FILE.tae — animations (id, header) and their events (type, start-end, raw parameter bytes).
/// Session 7: DS2 object TAEs (timeact/obj) — which animation ids an object has and what its events do.</summary>
public static class TaeDump
{
    public static int Run(string[] args)
    {
        var tae = TAE.Read(args[1]);
        Console.WriteLine($"TAE id={tae.ID} format={tae.Format} skeleton={tae.SkeletonName} sib={tae.SibName} animations={tae.Animations.Count}");
        foreach (var a in tae.Animations)
        {
            Console.WriteLine($"  anim {a.ID}  {a.MiniHeader?.GetType().Name} {DescribeHeader(a.MiniHeader)}  events={a.Events.Count}");
            foreach (var e in a.Events)
                Console.WriteLine($"    type {e.Type,4} {e.StartTime,7:0.###}-{e.EndTime,-7:0.###} {Convert.ToHexString(e.GetParameterBytes(false))}");
        }
        return 0;
    }

    static string DescribeHeader(TAE.Animation.AnimMiniHeader? h) => h switch
    {
        TAE.Animation.AnimMiniHeader.Standard s => $"loop={s.IsLoopByDefault} importHkx={s.ImportsHKX} importId={s.ImportHKXSourceAnimID}",
        TAE.Animation.AnimMiniHeader.ImportOtherAnim o => $"import anim {o.ImportFromAnimID}",
        _ => "",
    };
}
