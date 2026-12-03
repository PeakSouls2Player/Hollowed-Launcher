"""Find rip-relative references to a VA in the first .text (read-only). py xref.py VA"""
import sys, struct, exedis as e
import numpy as np
tgt = int(sys.argv[1], 16)
n, va, vs, ra, rs = e.secs[0]
buf = np.frombuffer(e.d, dtype=np.uint8, count=rs, offset=ra)
disp = buf[:-3].astype(np.int64) | (buf[1:-2].astype(np.int64) << 8) | (buf[2:-1].astype(np.int64) << 16) | (buf[3:].astype(np.int64) << 24)
disp = np.where(disp >= 2**31, disp - 2**32, disp)
pos = np.arange(len(disp), dtype=np.int64) + e.BASE + va
hits = []
for tail in range(0, 5):
    m = np.nonzero(pos + 4 + tail + disp == tgt)[0]
    hits += [(int(x), tail) for x in m]
for o, tail in sorted(hits):
    a = e.BASE + va + o
    # try to decode an instruction ending at a+4+tail
    for back in range(1, 8):
        st = a - back
        ins = list(e.md.disasm(e.d[e.off(st):e.off(st) + 16], st, 1))
        if ins and ins[0].address + ins[0].size == a + 4 + tail:
            print('%x: %s %s' % (st, ins[0].mnemonic, ins[0].op_str)); break
