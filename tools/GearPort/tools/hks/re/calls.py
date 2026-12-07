"""Find E8/E9 rel32 calls/jumps to a VA in the first .text. py calls.py VA"""
import sys, exedis as e, numpy as np
tgt = int(sys.argv[1], 16)
n, va, vs, ra, rs = e.secs[0]
buf = np.frombuffer(e.d, dtype=np.uint8, count=rs, offset=ra)
d = buf[1:-3].astype(np.int64) | (buf[2:-2].astype(np.int64) << 8) | (buf[3:-1].astype(np.int64) << 16) | (buf[4:].astype(np.int64) << 24)
d = np.where(d >= 2**31, d - 2**32, d)
pos = np.arange(len(d), dtype=np.int64) + e.BASE + va
m = np.nonzero(((buf[:-4] == 0xE8) | (buf[:-4] == 0xE9)) & (pos + 5 + d == tgt))[0]
for x in m: print(hex(e.BASE + va + int(x)))
