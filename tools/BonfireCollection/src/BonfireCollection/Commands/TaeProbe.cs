using SoulsFormats;
namespace BonfireCollection.Commands;
public static class TaeProbe
{
    public static int Run(string[] args)
    {
        TAE tae;
        if (args[1].Contains("DARK SOULS REMASTERED")) tae = TAE.Read(BND3.Read(args[1]).Files.First(f => f.Name.EndsWith(".tae")).Bytes);
        else tae = TAE.Read(BND4.Read(args[1]).Files.First(f => f.Name.EndsWith(".tae")).Bytes);
        Console.WriteLine($"format {tae.Format} id {tae.ID} flags {BitConverter.ToString(tae.Flags)} skel '{tae.SkeletonName}' sib '{tae.SibName}' bank {tae.EventBank} anims {tae.Animations.Count}");
        foreach (var a in tae.Animations.Take(6).Concat(tae.Animations.Where(a => a.MiniHeader is TAE.Animation.AnimMiniHeader.ImportOtherAnim).Take(3)))
        {
            string mh = a.MiniHeader switch
            {
                TAE.Animation.AnimMiniHeader.Standard s => $"Standard loop {s.IsLoopByDefault} importsHKX {s.ImportsHKX} delay {s.AllowDelayLoad} src {s.ImportHKXSourceAnimID}",
                TAE.Animation.AnimMiniHeader.ImportOtherAnim o => $"Import from {o.ImportFromAnimID} unk {o.Unknown}",
                _ => "null",
            };
            Console.WriteLine($"  {a.ID} '{a.AnimFileName}' {mh} events {a.Events.Count} groups {a.EventGroups.Count}");
            if (args.Length > 2) foreach (var e in a.Events) Console.WriteLine($"      ev type {e.Type} {e.StartTime:F3}-{e.EndTime:F3} group {(e.Group == null ? "-" : $"#{a.EventGroups.IndexOf(e.Group)} type {e.Group.GroupType} data {e.Group.GroupData.DataType}")} params {e.GetParameterBytes(false).Length}B");
        }
        return 0;
    }
}
