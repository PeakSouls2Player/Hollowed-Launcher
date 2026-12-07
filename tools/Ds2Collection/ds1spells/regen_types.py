"""Python twin of tests/DSCollection.Launcher.Model.Tests/Health/Ds2ItemTypesTableTests (same output), for machines without dotnet.
Usage: python3 regen_types.py PACK OUT_TSV"""
import sys, os, struct, hashlib, datetime
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__))); import merge_ds1_spells as m
pack, out = sys.argv[1], sys.argv[2]
f, _, b = m.load(os.path.join(pack, 'title', 'enc_regulation.bnd.dcx')); E = m.bnd_get(b)
def rows(p):
    ents, size = m.param_rows(p); return {e[0]: p[e[1]:e[1] + size] for e in ents}
it, ty = rows(E['itemparam.param']), rows(E['itemtypeparam.param'])
lines = ["# DS2 SotFS ItemParam ids of the Collection's DS2 pack with ItemTypeParam.itemCateType (1 = key item, the key list).",
 f"# Pack C:\\Modding\\Ds2Collection\\pack, title\\enc_regulation.bnd.dcx sha256 {hashlib.sha256(f).hexdigest().upper()}, read {datetime.datetime.utcnow():%Y-%m-%d}.",
 "# Ds2SaveWriter writes only ids listed here (anything else is not in this game: it stays in the launcher's DS2 vault) and",
 "# files every record in the list its type says (a key-typed record in the main list crashes the load).",
 "# Regenerate: DSC_REGEN_DS2_TYPES=1 dotnet test tests/DSCollection.Launcher.Model.Tests --filter Ds2ItemTypesTable", "ds2_id\tcate"]
miss = 0
for i in sorted(it):
    t = struct.unpack_from('<i', it[i], 64)[0]
    if t not in ty: miss += 1; continue
    lines.append(f"{i}\t{ty[t][24]}")
assert miss == 0, miss
open(out, 'w', newline='\n').write('\n'.join(lines) + '\n'); print(len(lines) - 6, 'rows')
