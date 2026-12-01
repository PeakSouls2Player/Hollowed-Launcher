"""Rows that differ between two GearPort ds2 regulation.bnd builds (encrypted or plain). Usage: OLD NEW"""
import sys, struct
from merge_ds1_spells import load, bnd_get, param_rows
import ds2cipher, zlib
def L(p):
    f = open(p,'rb').read()
    if f[:4] == b'BND4': return f
    try: return load(p)[2]
    except Exception:
        i = f.find(b'DCA\0'); return zlib.decompress(f[i+8:])
def rows(p):
    ents, size = param_rows(p); return {e[0]: p[e[1]:e[1]+size] for e in ents} if size else {}
def main(old, new):
    a = bnd_get(L(old)); b = bnd_get(L(new))
    for n in sorted(set(a) | set(b)):
        if a.get(n) == b.get(n): continue
        if not n.endswith('.param'): print('FILE', n, len(a.get(n, b'')), len(b.get(n, b''))); continue
        ra, rb = rows(a[n]), rows(b[n])
        ch = [i for i in rb if i in ra and ra[i] != rb[i]]; add = [i for i in rb if i not in ra]; rem = [i for i in ra if i not in rb]
        print(n, 'changed', len(ch), ch[:20], 'added', len(add), add[:10], 'removed', len(rem), rem[:10])
if __name__ == "__main__": main(sys.argv[1], sys.argv[2])
