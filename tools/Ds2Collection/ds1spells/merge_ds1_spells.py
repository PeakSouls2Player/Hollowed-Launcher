"""Adds the Collection's 20 DS1 spell ports (built from DSR data by Echoes' SpellPorter, rules SP1-SP8) to the clean DS2 pack.
Copies only each spell's own 5,000-id block: rows absent from vanilla in ItemParam/SpellParam/BulletParam/PlayerDamageParam/
LoadingDisplayItemParam, the SpEffectSpell events (whole file from the Echoes pack, checked to be clean's + these blocks),
the item name/description and the icon. Nothing else from Echoes. Usage: python3 merge_ds1_spells.py SRC_PACK DST_PACK VANILLA_REG"""
import sys, os, struct, zlib, shutil
HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, os.path.join(HERE, '..'))
import ds2cipher, fmg1
IDS = [31650000,31705000,31760000,31800000,31805000,31850000,32550000,32555000,32600000,32850000,32900000,32905000,32955000,
       33525000,33680000,33700000,33760000,33765000,34860000,34870000]
def blk(i): return any(s <= i < s + 5000 for s in IDS)

def load(path):
    f = open(path, 'rb').read(); d = ds2cipher.decrypt(f); i = d.find(b'DCA\0')
    return f, d[:i + 8], zlib.decompress(d[i + 8:])
def bnd_files(b):
    n = struct.unpack_from('<i', b, 0xc)[0]; hs = struct.unpack_from('<q', b, 0x20)[0]; out = []
    for k in range(n):
        o = 0x40 + k * hs; s, = struct.unpack_from('<q', b, o + 8); off, no = struct.unpack_from('<II', b, o + 0x10)
        name = b[no:b.index(b'\0', no)].decode('latin1').split('\\')[-1].lower(); out.append((name, o, off, s))
    return out
def bnd_get(b):
    return {n: b[off:off + s] for n, o, off, s in bnd_files(b)}
def bnd_replace(b, repl):
    files = bnd_files(b); data_start = struct.unpack_from('<q', b, 0x28)[0]
    assert data_start == min(off for _, _, off, _ in files)
    head = bytearray(b[:data_start]); body = bytearray()
    for n, o, off, s in sorted(files, key=lambda t: t[2]):
        data = repl.get(n, b[off:off + s])
        struct.pack_into('<q', head, o + 8, len(data)); struct.pack_into('<I', head, o + 0x10, data_start + len(body))
        body += data
    return bytes(head + body)

def param_rows(p):
    n = struct.unpack_from('<H', p, 0xa)[0]; data_off = struct.unpack_from('<I', p, 0x30)[0]
    ents = [struct.unpack_from('<qqq', p, 0x40 + j * 0x18) for j in range(n)]
    assert data_off == 0x40 + n * 0x18, 'unexpected param layout'
    offs = sorted(set(e[1] for e in ents)); size = offs[1] - offs[0] if len(offs) > 1 else None
    return ents, size
def param_add(p, src, ids):
    """New param = p + rows `ids` of src (row data copied, no name)."""
    ents, size = param_rows(p); sents, ssize = param_rows(src); assert size == ssize
    srow = {e[0]: src[e[1]:e[1] + size] for e in sents}
    rows = [(e[0], p[e[1]:e[1] + size], e[2]) for e in ents] + [(i, srow[i], None) for i in ids]
    rows.sort(key=lambda r: r[0]); n = len(rows)
    str_off = struct.unpack_from('<I', p, 0)[0]
    assert all(e[2] == 0 or e[2] >= str_off for e in ents), 'name offsets below the strings offset'
    strings = p[str_off:] if str_off < len(p) else b''
    data_off = 0x40 + n * 0x18; new_str = data_off + n * size
    empty = new_str + len(strings)                       # an empty name appended after the old strings
    head = bytearray(p[:0x40]); struct.pack_into('<H', head, 0xa, n); struct.pack_into('<I', head, 0x30, data_off)
    struct.pack_into('<I', head, 0, new_str)
    ent = bytearray(); data = bytearray()
    for k, (i, d, no) in enumerate(rows):
        if no is None: nno = empty
        elif no == 0: nno = 0
        else: nno = no - str_off + new_str
        ent += struct.pack('<qqq', i, data_off + k * size, nno); data += d
    return bytes(head + ent + data + strings + b'\0\0\0\0')

def ev_ids(e):
    n, off = struct.unpack_from('<qq', e, 0x10); return {struct.unpack_from('<q', e, off + k * 0x30)[0] for k in range(n)}

def main(src_pack, dst_pack, vanilla_reg):
    R = 'title/enc_regulation.bnd.dcx'
    _, _, sb = load(os.path.join(src_pack, R)); dfile, dhdr, db = load(os.path.join(dst_pack, R)); _, _, vb = load(vanilla_reg)
    S, D, V = bnd_get(sb), bnd_get(db), bnd_get(vb)
    repl = {}
    for name in sorted(S):
        if not name.endswith('.param') or name not in V: continue
        vid = {e[0] for e in param_rows(V[name])[0]}; did = {e[0] for e in param_rows(D[name])[0]}
        add = [e[0] for e in param_rows(S[name])[0] if e[0] not in vid and blk(e[0])]
        if not add: continue
        clash = [i for i in add if i in did]; assert not clash, (name, clash[:5])
        repl[name] = param_add(D[name], S[name], add); print(f'{name}: +{len(add)} rows')
    se, de = S['speffectspell.emevd'], D['speffectspell.emevd']
    extra = ev_ids(se) - ev_ids(de); assert ev_ids(de) <= ev_ids(se) and all(blk(i) for i in extra), sorted(i for i in extra if not blk(i))[:10]
    repl['speffectspell.emevd'] = se; print(f'speffectspell.emevd: +{len(extra)} events (Echoes pack file = clean + DS1 spell blocks)')
    nb = bnd_replace(db, repl)
    z = zlib.compress(nb, 9); hdr = bytearray(dhdr)
    i = hdr.find(b'DCS\0'); struct.pack_into('>II', hdr, i + 4, len(nb), len(z))
    out = ds2cipher.encrypt(bytes(hdr) + z, dfile[:32])
    assert zlib.decompress(ds2cipher.decrypt(out)[len(hdr):]) == nb
    open(os.path.join(dst_pack, R), 'wb').write(out); print('regulation', len(nb), 'bytes,', len(out), 'encrypted')
    # text
    for t in ('itemname', 'detailedexplanation'):
        rel = f'gamedata/menu/text/english/{t}.fmg'
        sd, _ = fmg1.read(open(os.path.join(src_pack, rel), 'rb').read())
        dd, dh = fmg1.read(open(os.path.join(dst_pack, rel), 'rb').read())
        for i in IDS:
            if sd.get(i) is not None: dd[i] = sd[i]
        open(os.path.join(dst_pack, rel), 'wb').write(fmg1.write(dd, dh)); print(t, 'names', sum(sd.get(i) is not None for i in IDS))
    # icons
    n = 0
    for i in IDS:
        rel = f'gamedata/menu/tex/icon/ic_{i:010d}.tpf'
        if os.path.exists(os.path.join(src_pack, rel)): shutil.copyfile(os.path.join(src_pack, rel), os.path.join(dst_pack, rel)); n += 1
    print('icons', n)

if __name__ == '__main__': main(*sys.argv[1:4])
