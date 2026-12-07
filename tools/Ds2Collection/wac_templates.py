"""While the pack has no GearPort movesets, GearPort weapons whose WeaponActionCategory is GearPort's own (its attacks name
animations only the moveset anibnd has) use their template weapon's vanilla category instead.
Usage: python3 wac_templates.py PACK VANILLA_REG WEAPON_ROWS_TSV   (idempotent; prints what it changed)"""
import sys, os, struct, csv, zlib
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), 'ds1spells')); import merge_ds1_spells as m, ds2cipher
pack, vreg, tsv = sys.argv[1:4]
R = os.path.join(pack, 'title', 'enc_regulation.bnd.dcx')
f, hdr, b = m.load(R); P = m.bnd_get(b); _, _, vb = m.load(vreg); V = m.bnd_get(vb)
def rows(p):
    e, s = m.param_rows(p); return {x[0]: (x[1], s) for x in e}
W = bytearray(P['weaponparam.param']); WR = rows(bytes(W)); VWp = V['weaponparam.param']; VW = rows(VWp)
vwac = set(rows(V['weaponactioncategoryparam.param']))
tpl = {int(r['ds2Weapon']): int(r['template']) for r in csv.DictReader(open(tsv), delimiter='\t') if r['ds2Weapon'].isdigit()}
changed = []
for wid, t in sorted(tpl.items()):
    if wid not in WR or t not in VW: continue
    off = WR[wid][0] + 12; cur = struct.unpack_from('<I', W, off)[0]
    if cur in vwac: continue
    tw = struct.unpack_from('<I', VWp, VW[t][0] + 12)[0]
    struct.pack_into('<I', W, off, tw); changed.append((wid, cur, tw))
print(len(changed), 'weapons moved to their template category:', changed)
if changed:
    nb = m.bnd_replace(b, {'weaponparam.param': bytes(W)})
    z = zlib.compress(nb, 9); h = bytearray(hdr); i = h.find(b'DCS\0'); struct.pack_into('>II', h, i + 4, len(nb), len(z))
    out = ds2cipher.encrypt(bytes(h) + z, f[:32]); assert zlib.decompress(ds2cipher.decrypt(out)[len(h):]) == nb
    open(R, 'wb').write(out)
