using System.Buffers.Binary;

namespace Lordran.Tools.Formats.Morpheme;

/// <summary>
/// GearPort addition to Echoes' <see cref="NmbNetClone"/> (same namespace, partial class): c0001's melee attack SM 1610
/// enters every attack state from TWO hubs (R states from hubs 0 and 1 = Selector Out/In R, L states from 2 and 3;
/// research ds2-movesets E12/E13), while <see cref="NmbNetClone.AddCategoryOn"/> clones one incoming transition. A clone
/// therefore gets its other entries here.
/// </summary>
public sealed partial class NmbNetClone
{
    /// <summary>MV12 (test, GEARPORT_SHARE_CONDS=1): a cloned transition's control-parameter range condition (types 625 / 627,
    /// stateless) reuses an identical condition already in the SM instead of appending a copy. c0001's SM 1610 then gains one
    /// condition per port instead of one per entry hub (10 weapons: +87 instead of +348; vanilla's largest SM has 424). Evidence
    /// for the DS2 size limit (11-03: 671 records / 454 conditions boot, 851 / 574 crash in the menus).</summary>
    public static readonly bool ShareConditions = Environment.GetEnvironmentVariable("GEARPORT_SHARE_CONDS") == "1";
    static ushort AddCond(NmbNetEdit.SmDef sm, byte[] c)
    {
        if (ShareConditions && BitConverter.ToUInt16(c, 0) is 625 or 627)
            for (int k = 0; k < sm.Conds.Count; k++)
                if (sm.Conds[k].AsSpan().SequenceEqual(c)) return (ushort)k;
        sm.Conds.Add(c); return (ushort)(sm.Conds.Count - 1);
    }
    /// <summary>
    /// A new transition into <paramref name="clonedState"/> (a state <see cref="AddCategoryOn"/> made from
    /// <paramref name="templateState"/>): a copy of the template's incoming transition from SM record
    /// <paramref name="hubIndex"/>, with its single-value float condition on <paramref name="categoryCp"/> (CPFloatInRange,
    /// type 627) set to [<paramref name="value"/>, value]. As in CloneState: the transition node gets the next node id,
    /// children (hub, clone), def parent = the SM; the SM gains one condition per template condition, one transition record,
    /// the hub's exit lists and the SM's child list grow; node count, node table, multiply-connected list, per-node table,
    /// node names and request distributors are extended. Returns the new transition node.
    /// </summary>
    public int AddEntry(int clonedState, int templateState, int hubIndex, float value, string categoryCp) => AddEntry(clonedState, templateState, hubIndex, value, categoryCp, -1);

    /// <summary>spell-look 11-16: <paramref name="templateTransition"/> ≥ 0 names the template transition node to copy, for a
    /// state entered TWICE from the same hub (c0001 SM 4620's chant states: IsMoving in [0,0] and its inverse).</summary>
    public int AddEntry(int clonedState, int templateState, int hubIndex, float value, string categoryCp, int templateTransition) =>
        AddEntry(clonedState, templateState, hubIndex, value, categoryCp, templateTransition, null);

    /// <summary><paramref name="cloneMap"/>: the clone's template → clone node ids (CloneResult.IdMap), so a transition that names
    /// a sub-state inside the template (402 transitions into SM 4620's chant states name state 4625 / 4734: rule S7) names the
    /// clone's instead.</summary>
    public int AddEntry(int clonedState, int templateState, int hubIndex, float value, string categoryCp, int templateTransition, IReadOnlyDictionary<int, int>? cloneMap)
    {
        var x = X; var net = new NmbNetwork(x);
        int sm = net.GetNode(templateState).Parent;
        if (net.GetNode(clonedState).Parent != sm) throw new InvalidDataException($"AddEntry: state {clonedState} is not in SM {sm}");
        var items = NmbNetEdit.BuildItems(x);
        var nodeItems = items.Where(i => i.Kind == "node").ToDictionary(i => i.Idx);
        var ends = NmbNetEdit.NodeEnds(x);
        var model = NmbNetEdit.ReadSmNode(x, net.GetNode(sm).Offset, ends[sm]);
        var def = model.Sm;
        var nodes = def.States.Select(s => (int)s.Node).ToList();
        int tidx = nodes.IndexOf(templateState), cidx = nodes.IndexOf(clonedState);
        var inc = def.States.FirstOrDefault(s => net.GetNode(s.Node).Type is 400 or 402 && s.Dst == tidx && s.Src == hubIndex && (templateTransition < 0 || s.Node == templateTransition))
            ?? throw new InvalidDataException($"SM {sm}: no transition from record {hubIndex} into state {templateState}");
        int nn = net.NodeCount, newTrans = nn;
        int hubNode = hubIndex != 0xFFFF ? nodes[hubIndex] : 0xFFFF;
        var map = cloneMap != null ? new Dictionary<int, int>(cloneMap) : [];
        map[templateState] = clonedState; map[inc.Node] = newTrans;
        var tb = PatchNodeIds(net, inc.Node, nodeItems[inc.Node].Data, map);
        P16(tb, 0x08, sm);
        long pCh = (long)BinaryPrimitives.ReadUInt64LittleEndian(tb.AsSpan(0x20));
        P16(tb, (int)pCh, hubNode); P16(tb, (int)pCh + 2, clonedState);
        var newItem = new NmbNetEdit.Item { Kind = "node", Data = tb, Align = 4, Idx = newTrans, Phase = net.GetNode(inc.Node).Offset % 16 };
        // conditions: copies of the template transition's, the category value replaced
        var names = NmbNetEdit.NodeNames(x);
        var newConds = new List<ushort>();
        int replaced = 0;
        foreach (int ci in inc.Entry)
        {
            var c = (byte[])def.Conds[ci].Clone();
            if (U16(c, 0) == 627 && names.TryGetValue(U16(c, 0x48), out var cn) && cn == "ControlParameters|" + categoryCp)
            {
                BinaryPrimitives.WriteSingleLittleEndian(c.AsSpan(0x4C), value); BinaryPrimitives.WriteSingleLittleEndian(c.AsSpan(0x50), value);
                replaced++;
            }
            else if (U16(c, 0) is 602 or 603 or 610 or 611 or 617 or 618) throw new InvalidDataException($"SM {sm} transition {inc.Node}: condition type {U16(c, 0)} names a node (not supported by AddEntry)");
            newConds.Add(AddCond(def, c));
        }
        if (replaced != 1) throw new InvalidDataException($"SM {sm} transition {inc.Node}: {replaced} conditions on {categoryCp}");
        int newTrIdx = def.States.Count;
        def.States.Add(new NmbNetEdit.SmState { Node = (ushort)newTrans, Entry = newConds, Src = (ushort)hubIndex, Dst = (ushort)cidx });
        var hub = hubIndex == 0xFFFF ? def.Glob : def.States[hubIndex];
        hub.ExitConds = [.. hub.ExitConds, .. newConds];
        hub.ExitTrans = [.. hub.ExitTrans, (ushort)newTrIdx];
        model.Children = [.. model.Children, (ushort)newTrans];
        nodeItems[sm].Data = NmbNetEdit.WriteSmNode(model);
        // tables (CloneState's, for one node)
        int nn2 = nn + 1;
        var n0 = items.First(i => i.Kind == "node0");
        BinaryPrimitives.WriteUInt32LittleEndian(n0.Data.AsSpan(0x90), (uint)nn2);
        var tab = items.First(i => i.Kind == "node_table");
        var all = new Dictionary<int, NmbNetEdit.Item>(nodeItems) { [0] = n0, [newTrans] = newItem };
        tab.Data = new byte[8 * nn2];
        tab.Ptrs = [.. Enumerable.Range(1, nn2 - 1).Select(i => (8 * i, all[i], 0L))];
        if ((U16(x, net.GetNode(inc.Node).Offset + 4) & 0x80) != 0)
        {
            var lC = items.First(i => i.Kind == "idlistC");
            lC.Data = NmbNetEdit.RebuildIdList(lC.Data, [.. NmbNetEdit.IdsOf(lC.Data), newTrans]);
        }
        var pn = items.First(i => i.Kind == "pernode");
        int cnt = U16(pn.Data, 0x1A);
        var d = new List<byte>(pn.Data[..(0x20 + 2 * cnt)]);
        var dArr = d.ToArray(); P16(dArr, 0x1A, nn2); d = [.. dArr];
        d.AddRange(new byte[2]);
        while (d.Count % 4 != 0) d.Add(0xCD);
        pn.Data = d.ToArray();
        var nmt = items.First(i => i.Kind == "names");
        var st = NmbNetEdit.StringTable(nmt.Data, 0);
        uint empty = st.First(e => e.Name.Length == 0).Off;
        nmt.Data = NmbNetEdit.RebuildStrtab(nmt.Data, [.. st.Select(e => (e.Id, e.Off)), ((uint)newTrans, empty)]);
        foreach (var it in items.Where(i => i.Kind == "dist"))
        {
            int c2 = (int)BinaryPrimitives.ReadUInt32LittleEndian(it.Data.AsSpan(8));
            long p1 = (long)BinaryPrimitives.ReadUInt64LittleEndian(it.Data.AsSpan(0x10));
            var lst = Enumerable.Range(0, c2).Select(k => (int)U16(it.Data, (int)p1 + 2 * k)).ToList();
            if (!lst.Contains(inc.Node)) continue;
            var lst2 = lst.Append(newTrans).ToList();
            var dd = new List<byte>(it.Data[..0x30]);
            var ddA = dd.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(ddA.AsSpan(8), (uint)lst2.Count); BinaryPrimitives.WriteUInt64LittleEndian(ddA.AsSpan(0x10), 0x30);
            dd = [.. ddA];
            foreach (int v in lst2) { dd.Add((byte)v); dd.Add((byte)(v >> 8)); }
            while (dd.Count % 4 != 0) dd.Add(0xCD);
            it.Data = dd.ToArray();
        }
        int last = items.FindLastIndex(i => i.Kind == "node");
        items.Insert(last + 1, newItem);
        X = NmbNetEdit.Emit(items);
        return newTrans;
    }
}

/// <summary>
/// GearPort: many category clones into ONE state machine in a single pass (GearPort port-ds2-movesets, rule MV4). Each
/// <see cref="NmbNetClone.CloneState"/> / <see cref="NmbNetClone.AddEntry"/> re-parses and re-emits the whole network
/// (O(nodes)), which is quadratic over ~700 clones of SM 1610 (≈130 s for 37 weapons). The batch applies exactly the same
/// per-request steps in the same order (same node ids, conditions, state records, list orders) to one parsed model and emits
/// once: the result equals the sequential calls byte for byte (checked on the Black Knight Sword build).
/// Restrictions (those of the moveset use): the clone goes into the template's own SM, entered from the template
/// transition's own hub; no extra id maps / CP remaps.
/// </summary>
public sealed partial class NmbNetClone
{
    public sealed record BatchRequest(int TemplateState, float Value, IReadOnlyList<int> Hubs, int KeepClip = -1);
    /// <summary>MV13 (default on; GEARPORT_PRUNE_CLASSES=0 turns it off): a clone keeps only the class leaf that plays <see cref="BatchRequest.KeepClip"/>:
    /// each top AttackID switch (type 131, a subtree of switches and anim leaves only) whose leaves include that clip is replaced in
    /// the clone by that one leaf (the other weapon classes' leaves are never requested by a ported weapon). ~35 → ~8 nodes per
    /// cloned state; tells DS2's SM-record limit from a network-size limit (11-03/04: 13030 nodes / 671 records boot, 15058 / 851 crash).</summary>
    public static readonly bool PruneClasses = Environment.GetEnvironmentVariable("GEARPORT_PRUNE_CLASSES") != "0";
    /// <summary>MV14 (default on, with MV13; GEARPORT_SHARE_BRANCHES=0 turns it off): a FilterTransforms branch (type 105) of the template state
    /// that holds no switch and no leaf of <see cref="BatchRequest.KeepClip"/> (c0001 SM 1610: the SideWalkRotation blend every
    /// attack state carries) is not copied: the clone references the template's own branch, as vanilla already shares nodes
    /// across states (e.g. PassThrough 5957). ~16 fewer nodes per cloned state.</summary>
    public static readonly bool ShareBranches = Environment.GetEnvironmentVariable("GEARPORT_SHARE_BRANCHES") != "0";
    public sealed record BatchResult(CloneResult Result, List<int> EntryTransitions);

    public List<BatchResult> CloneBatch(IReadOnlyList<BatchRequest> reqs, string categoryCp)
    {
        var x = X; var net = new NmbNetwork(x);
        var items = NmbNetEdit.BuildItems(x);
        var nodeItems = items.Where(i => i.Kind == "node").ToDictionary(i => i.Idx);
        var ends = NmbNetEdit.NodeEnds(x);
        var names = NmbNetEdit.NodeNames(x);
        var refsOf = new Dictionary<int, List<int>>();
        foreach (var nd in net.Nodes())
            foreach (int c in nd.Children)
                if (c != 0xFFFF) { if (!refsOf.TryGetValue(c, out var l)) refsOf[c] = l = []; if (!l.Contains(nd.Index)) l.Add(nd.Index); }
        List<int> DefChain(int a) { var l = new List<int>(); for (int k = a, g = 0; k != 0xFFFF && g <= net.NodeCount; k = net.GetNode(k).Parent, g++) l.Add(k); return l; }
        var models = new Dictionary<int, NmbNetEdit.SmNodeModel>();
        NmbNetEdit.SmNodeModel ModelOf(int i) => models.TryGetValue(i, out var m) ? m : models[i] = NmbNetEdit.ReadSmNode(x, net.GetNode(i).Offset, ends[i]);
        int nn = net.NodeCount;
        var newItems = new List<NmbNetEdit.Item>();
        var addSms = new List<int>(); var addC = new List<int>(); var addEm = new List<int>();
        var dists = items.Where(i => i.Kind == "dist").Select(it =>
        {
            int c2 = (int)BinaryPrimitives.ReadUInt32LittleEndian(it.Data.AsSpan(8));
            long p1 = (long)BinaryPrimitives.ReadUInt64LittleEndian(it.Data.AsSpan(0x10));
            return (Item: it, List: Enumerable.Range(0, c2).Select(k => (int)U16(it.Data, (int)p1 + 2 * k)).ToList(), Changed: false);
        }).ToList();
        var results = new List<BatchResult>();
        var subCache = new Dictionary<int, (List<int> Sub, Dictionary<int, int> CopyRoots, int Owned)>();
        var sharedCopy = new Dictionary<int, int>();         // MV14: template branch root → its one shared copy
        foreach (var rq in reqs)
        {
            int templateSm = rq.TemplateState;
            var tpl = net.GetNode(templateSm);
            int parent = tpl.Parent;
            var model = ModelOf(parent);
            var sm = model.Sm;
            var tnodes = sm.States.Select(s => (int)s.Node).ToList();
            int tidx = tnodes.IndexOf(templateSm);
            var inc = sm.States.FirstOrDefault(s => s.Node < net.NodeCount && net.GetNode(s.Node).Type is 400 or 402 && s.Dst == tidx) ?? throw new InvalidDataException($"SM {templateSm} has no incoming transition");
            int hubIdx = inc.Src;
            int hubNode = hubIdx != 0xFFFF ? tnodes[hubIdx] : 0xFFFF;
            if (!subCache.TryGetValue(templateSm, out var sc))
            {
                var sub0 = Subtree(templateSm);
                var sub = new List<int>(sub0);
                var parentChain = DefChain(parent);
                var inClone = sub.ToHashSet();
                var copyRoots = new Dictionary<int, int>();
                for (int k = 0; k < sub.Count; k++)
                {
                    var nd = net.GetNode(sub[k]);
                    if (nd.Type is 400 or 402) continue;
                    foreach (int c in nd.Children)
                    {
                        if (c == 0xFFFF || inClone.Contains(c)) continue;
                        int owner = net.GetNode(c).Parent;
                        var chains = refsOf[c].Where(r => net.GetNode(r).Type is not (400 or 402)).Select(DefChain).Append(parentChain).ToList();
                        var common = chains[0].Where(a => chains.Skip(1).All(l => l.Contains(a))).ToList();
                        if (common.Count > 0 && owner != common[0] && common.Contains(owner)) continue;
                        foreach (int s in Subtree(c)) if (inClone.Add(s)) sub.Add(s);
                        copyRoots[c] = owner;
                    }
                }
                subCache[templateSm] = sc = (sub, copyRoots, sub0.Count);
            }
            if (sc.CopyRoots.Count > 0) Log.Add($"category {rq.Value}: copied {sc.Sub.Count - sc.Owned} nodes the template shares from outside it (roots {string.Join(", ", sc.CopyRoots.Select(kv => $"{kv.Key} owned by {kv.Value}"))})");
            // MV13: per request, the class switches replaced by the one leaf that plays KeepClip
            var subst = new Dictionary<int, int>();          // switch → kept leaf
            var dropped = new HashSet<int>();
            var branchTo = new Dictionary<int, int>();       // MV14: shared branch root → its shared copy
            if (PruneClasses && rq.KeepClip >= 0)
                foreach (int s0 in sc.Sub)
                {
                    var sn = net.GetNode(s0);
                    if (sn.Type != 131 || dropped.Contains(s0) || sn.Parent == 0xFFFF || net.GetNode(sn.Parent).Type == 131) continue;
                    var st0 = Subtree(s0);
                    if (st0.Any(o => net.GetNode(o).Type is not (131 or 104)) || !st0.All(sc.Sub.Contains)) continue;
                    int keep = st0.FirstOrDefault(o => net.GetNode(o).Type == 104 && net.GetNode(o).Attribs.Any(a => a.Type == 21 && net.ClipIndex(a) == rq.KeepClip), -1);
                    if (keep < 0) continue;
                    subst[s0] = keep;
                    foreach (int o in st0) if (o != keep) dropped.Add(o);
                }
            if (ShareBranches && rq.KeepClip >= 0)
                foreach (int s0 in sc.Sub)
                {
                    var sn = net.GetNode(s0);
                    if (sn.Type != 105 || dropped.Contains(s0) || !sc.Sub.Contains(sn.Parent)) continue;
                    var st0 = Subtree(s0);
                    if (!st0.All(sc.Sub.Contains) || st0.Any(o => net.GetNode(o).Type is 131 or 10 or 400 or 402)
                        || st0.Any(o => net.GetNode(o).Type == 104 && net.GetNode(o).Attribs.Any(a => a.Type == 21 && net.ClipIndex(a) == rq.KeepClip))) continue;
                    foreach (int o in st0) dropped.Add(o);
                    if (!sharedCopy.TryGetValue(s0, out int root))
                    {
                        // one copy per template branch, owned above the SM (vanilla's shared-node rule D1-D3: flag 0x80, def
                        // parent strictly above the referrers' common ancestor)
                        var cmap = new Dictionary<int, int>();
                        for (int k = 0; k < st0.Count; k++) cmap[st0[k]] = nn + k;
                        int above = net.GetNode(parent).Parent;
                        foreach (int o in st0)
                        {
                            var d = PatchNodeIds(net, o, nodeItems[o].Data, cmap);
                            if (o == s0) { P16(d, 0x08, above); P16(d, 0x04, U16(d, 0x04) | 0x80); }
                            newItems.Add(new NmbNetEdit.Item { Kind = "node", Data = d, Align = 4, Idx = cmap[o], Phase = net.GetNode(o).Offset % 16 });
                            if (o == s0 || (U16(x, net.GetNode(o).Offset + 4) & 0x80) != 0) addC.Add(cmap[o]);
                            if (net.GetNode(o).Type == 153) addEm.Add(cmap[o]);
                        }
                        for (int dI = 0; dI < dists.Count; dI++)
                        {
                            var add = dists[dI].List.Where(cmap.ContainsKey).Select(o => cmap[o]).ToList();
                            if (add.Count > 0) dists[dI] = (dists[dI].Item, [.. dists[dI].List, .. add], true);
                        }
                        nn += st0.Count;
                        sharedCopy[s0] = root = cmap[s0];
                    }
                    branchTo[s0] = root;
                }
            var subL = dropped.Count == 0 ? sc.Sub : sc.Sub.Where(o => !dropped.Contains(o)).ToList();
            if (dropped.Count > 0) Log.Add($"category {rq.Value}: pruned {dropped.Count} other-class nodes of {templateSm} ({subst.Count} switches → leaf)");
            var idmap = new Dictionary<int, int>();
            for (int k = 0; k < subL.Count; k++) idmap[subL[k]] = nn + k;
            var pmap = new Dictionary<int, int>(idmap);
            foreach (var (sw, lf) in subst) pmap[sw] = idmap[lf];
            foreach (var (br, cp) in branchTo) pmap[br] = cp;
            int newTrans = nn + subL.Count;
            var mine = new List<NmbNetEdit.Item>();
            foreach (int old in subL)
                mine.Add(new NmbNetEdit.Item { Kind = "node", Data = PatchNodeIds(net, old, nodeItems[old].Data, pmap), Align = 4, Idx = idmap[old], Phase = net.GetNode(old).Offset % 16 });
            foreach (var (sw, lf) in subst) P16(mine[subL.IndexOf(lf)].Data, 0x08, pmap[net.GetNode(sw).Parent]);
            var tmap = new Dictionary<int, int>(idmap) { [inc.Node] = newTrans };
            var tb = PatchNodeIds(net, inc.Node, nodeItems[inc.Node].Data, tmap);
            P16(tb, 0x08, parent);
            long pCh = (long)BinaryPrimitives.ReadUInt64LittleEndian(tb.AsSpan(0x20));
            P16(tb, (int)pCh, hubNode); P16(tb, (int)pCh + 2, idmap[templateSm]);
            mine.Add(new NmbNetEdit.Item { Kind = "node", Data = tb, Align = 4, Idx = newTrans, Phase = net.GetNode(inc.Node).Offset % 16 });
            P16(mine[0].Data, 0x08, parent);
            foreach (var (root, owner) in sc.CopyRoots)
                if (!idmap.ContainsKey(owner) && subL.Contains(root)) P16(mine[subL.IndexOf(root)].Data, 0x08, parent);
            List<ushort> Conds(NmbNetEdit.SmState from, IReadOnlyDictionary<int, int>? remap, bool strict, int incNode)
            {
                var newConds = new List<ushort>();
                int replaced = 0;
                foreach (int ci in from.Entry)
                {
                    var c = (byte[])sm.Conds[ci].Clone();
                    int t = U16(c, 0);
                    if (t == 627 && names.TryGetValue(U16(c, 0x48), out var cn) && cn == "ControlParameters|" + categoryCp)
                    {
                        BinaryPrimitives.WriteSingleLittleEndian(c.AsSpan(0x4C), rq.Value); BinaryPrimitives.WriteSingleLittleEndian(c.AsSpan(0x50), rq.Value);
                        replaced++;
                    }
                    else if (t == 625 && categoryCp != "AttackCategory_Ene" && names.TryGetValue(U16(c, 0x48), out var cni) && cni == "ControlParameters|" + categoryCp)
                    {
                        if (!strict) { BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(0x4C), (int)rq.Value); BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(0x50), (int)rq.Value); }
                    }
                    else if (t is 602 or 603 or 610 or 611 or 617 or 618)
                    {
                        if (strict) throw new InvalidDataException($"SM {parent} transition {incNode}: condition type {t} names a node (not supported by AddEntry)");
                        int v = U16(c, 0x48); P16(c, 0x48, remap!.TryGetValue(v, out int w) ? w : v);
                        if (t == 611) { v = U16(c, 0x54); P16(c, 0x54, remap.TryGetValue(v, out w) ? w : v); }
                    }
                    newConds.Add(AddCond(sm, c));
                }
                if (strict && replaced != 1) throw new InvalidDataException($"SM {parent} transition {incNode}: {replaced} conditions on {categoryCp}");
                return newConds;
            }
            var conds = Conds(inc, tmap, false, inc.Node);
            int newStateIdx = sm.States.Count;
            sm.States.Add(new NmbNetEdit.SmState { Node = (ushort)idmap[templateSm] });
            int newTrIdx = sm.States.Count;
            sm.States.Add(new NmbNetEdit.SmState { Node = (ushort)newTrans, Entry = conds, Src = (ushort)hubIdx, Dst = (ushort)newStateIdx });
            var hub = hubIdx == 0xFFFF ? sm.Glob : sm.States[hubIdx];
            hub.ExitConds = [.. hub.ExitConds, .. conds];
            hub.ExitTrans = [.. hub.ExitTrans, (ushort)newTrIdx];
            model.Children = [.. model.Children, (ushort)idmap[templateSm], (ushort)newTrans];
            addSms.AddRange(subL.Where(o => net.GetNode(o).Type == 10).Select(o => idmap[o]));
            addC.AddRange(subL.Where(o => (U16(x, net.GetNode(o).Offset + 4) & 0x80) != 0).Select(o => idmap[o]));
            if ((U16(x, net.GetNode(inc.Node).Offset + 4) & 0x80) != 0) addC.Add(newTrans);
            addEm.AddRange(subL.Where(o => net.GetNode(o).Type == 153).Select(o => idmap[o]));
            for (int d = 0; d < dists.Count; d++)
            {
                var add = dists[d].List.Where(idmap.ContainsKey).Select(o => idmap[o]).ToList();
                if (add.Count == 0) continue;
                dists[d] = (dists[d].Item, [.. dists[d].List, .. add], true);
            }
            newItems.AddRange(mine);
            nn = newTrans + 1;
            // further hubs (AddEntry)
            var entries = new List<int>();
            int cidx = newStateIdx;
            foreach (int h in rq.Hubs.Where(h => h != hubIdx))
            {
                var inc2 = sm.States.FirstOrDefault(s => s.Node < net.NodeCount && net.GetNode(s.Node).Type is 400 or 402 && s.Dst == tidx && s.Src == h)
                    ?? throw new InvalidDataException($"SM {parent}: no transition from record {h} into state {templateSm}");
                int nt = nn;
                int hubNode2 = h != 0xFFFF ? tnodes[h] : 0xFFFF;
                var tb2 = PatchNodeIds(net, inc2.Node, nodeItems[inc2.Node].Data, new Dictionary<int, int> { [templateSm] = idmap[templateSm], [inc2.Node] = nt });
                P16(tb2, 0x08, parent);
                long pCh2 = (long)BinaryPrimitives.ReadUInt64LittleEndian(tb2.AsSpan(0x20));
                P16(tb2, (int)pCh2, hubNode2); P16(tb2, (int)pCh2 + 2, idmap[templateSm]);
                newItems.Add(new NmbNetEdit.Item { Kind = "node", Data = tb2, Align = 4, Idx = nt, Phase = net.GetNode(inc2.Node).Offset % 16 });
                var conds2 = Conds(inc2, null, true, inc2.Node);
                int trIdx2 = sm.States.Count;
                sm.States.Add(new NmbNetEdit.SmState { Node = (ushort)nt, Entry = conds2, Src = (ushort)h, Dst = (ushort)cidx });
                var hub2 = h == 0xFFFF ? sm.Glob : sm.States[h];
                hub2.ExitConds = [.. hub2.ExitConds, .. conds2];
                hub2.ExitTrans = [.. hub2.ExitTrans, (ushort)trIdx2];
                model.Children = [.. model.Children, (ushort)nt];
                if ((U16(x, net.GetNode(inc2.Node).Offset + 4) & 0x80) != 0) addC.Add(nt);
                for (int d = 0; d < dists.Count; d++)
                    if (dists[d].List.Contains(inc2.Node)) dists[d] = (dists[d].Item, [.. dists[d].List, nt], true);
                entries.Add(nt);
                nn = nt + 1;
            }
            results.Add(new BatchResult(new CloneResult { IdMap = idmap, FullMap = pmap, NewSm = idmap[templateSm], NewTransition = newTrans }, entries));
            if (nn > 0xFFFF) throw new InvalidDataException($"network would hold {nn} nodes: node ids are 16-bit (max 65535)");
        }
        if (results.Count == 0) return results;
        foreach (var (i, m) in models) nodeItems[i].Data = NmbNetEdit.WriteSmNode(m);
        // tables, once
        int nn0 = net.NodeCount, nn2 = nn, total = nn2 - nn0;
        var n0 = items.First(i => i.Kind == "node0");
        BinaryPrimitives.WriteUInt32LittleEndian(n0.Data.AsSpan(0x90), (uint)nn2);
        var tab = items.First(i => i.Kind == "node_table");
        var all = new Dictionary<int, NmbNetEdit.Item>(nodeItems) { [0] = n0 };
        foreach (var it in newItems) all[it.Idx] = it;
        tab.Data = new byte[8 * nn2];
        tab.Ptrs = [.. Enumerable.Range(1, nn2 - 1).Select(i => (8 * i, all[i], 0L))];
        var smlist = items.First(i => i.Kind == "smlist"); var lC = items.First(i => i.Kind == "idlistC"); var em = items.First(i => i.Kind == "emitters");
        smlist.Data = NmbNetEdit.RebuildIdList(smlist.Data, [.. NmbNetEdit.IdsOf(smlist.Data), .. addSms]);
        if (addC.Count > 0) lC.Data = NmbNetEdit.RebuildIdList(lC.Data, [.. NmbNetEdit.IdsOf(lC.Data), .. addC]);
        if (addEm.Count > 0) em.Data = NmbNetEdit.RebuildIdList(em.Data, [.. NmbNetEdit.IdsOf(em.Data), .. addEm]);
        var pn = items.First(i => i.Kind == "pernode");
        int cnt = U16(pn.Data, 0x1A);
        var d0 = new List<byte>(pn.Data[..(0x20 + 2 * cnt)]);
        var dArr = d0.ToArray(); P16(dArr, 0x1A, nn2); d0 = [.. dArr];
        d0.AddRange(new byte[2 * total]);
        while (d0.Count % 4 != 0) d0.Add(0xCD);
        pn.Data = d0.ToArray();
        var nmt = items.First(i => i.Kind == "names");
        var st = NmbNetEdit.StringTable(nmt.Data, 0);
        uint empty = st.First(e => e.Name.Length == 0).Off;
        nmt.Data = NmbNetEdit.RebuildStrtab(nmt.Data, [.. st.Select(e => (e.Id, e.Off)), .. Enumerable.Range(nn0, total).Select(i => ((uint)i, empty))]);
        foreach (var (it, lst2, changed) in dists)
        {
            if (!changed) continue;
            var dd = new List<byte>(it.Data[..0x30]);
            var ddA = dd.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(ddA.AsSpan(8), (uint)lst2.Count); BinaryPrimitives.WriteUInt64LittleEndian(ddA.AsSpan(0x10), 0x30);
            dd = [.. ddA];
            foreach (int v in lst2) { dd.Add((byte)v); dd.Add((byte)(v >> 8)); }
            while (dd.Count % 4 != 0) dd.Add(0xCD);
            it.Data = dd.ToArray();
        }
        int last = items.FindLastIndex(i => i.Kind == "node");
        items.InsertRange(last + 1, newItems);
        X = NmbNetEdit.Emit(items);
        return results;
    }
}
