"""Copy changed rows of one param from a GearPort ds2 regulation.bnd into the pack's enc_regulation (in place, same row size).
Usage: GP_NEW PACK PARAM id,id,..."""
import sys, os, struct, zlib, shutil
from merge_ds1_spells import load, bnd_get, bnd_replace, param_rows
import ds2cipher
from diff_gp import L
gp, pack, pname, ids = sys.argv[1], sys.argv[2], sys.argv[3], [int(x) for x in sys.argv[4].split(',')]
R = os.path.join('title', 'enc_regulation.bnd.dcx'); path = os.path.join(pack, R)
src = bnd_get(L(gp))[pname]; dfile, dhdr, db = load(path); dst = bytearray(bnd_get(db)[pname])
se, ss = param_rows(src); de, ds = param_rows(bytes(dst)); assert ss == ds
srow = {e[0]: src[e[1]:e[1]+ss] for e in se}; doff = {e[0]: e[1] for e in de}
for i in ids:
    assert i in doff, f'{i} not in pack'; dst[doff[i]:doff[i]+ds] = srow[i]
nb = bnd_replace(db, {pname: bytes(dst)})
z = zlib.compress(nb, 9); hdr = bytearray(dhdr); k = hdr.find(b'DCS\0'); struct.pack_into('>II', hdr, k + 4, len(nb), len(z))
out = ds2cipher.encrypt(bytes(hdr) + z, dfile[:32]); assert zlib.decompress(ds2cipher.decrypt(out)[len(hdr):]) == nb
open(path, 'wb').write(out); print('patched', len(ids), pname, 'rows')
