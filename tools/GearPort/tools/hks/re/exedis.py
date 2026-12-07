"""Read-only capstone view of DarkSoulsIII.exe. py exedis.py VA [count] | py exedis.py find HEXBYTES"""
import sys, struct, capstone
EXE = r"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS III\Game\DarkSoulsIII.exe"
d = open(EXE, 'rb').read()
pe = struct.unpack_from('<I', d, 0x3c)[0]
nsec = struct.unpack_from('<H', d, pe + 6)[0]; opt = struct.unpack_from('<H', d, pe + 20)[0]
secs = []
for i in range(nsec):
    o = pe + 24 + opt + 40 * i
    name = d[o:o+8].rstrip(b'\0').decode(); vs, va, rs, ra = struct.unpack_from('<IIII', d, o + 8)
    secs.append((name, va, vs, ra, rs))
BASE = 0x140000000
def off(vaddr):
    r = vaddr - BASE
    for n, va, vs, ra, rs in secs:
        if va <= r < va + max(vs, rs): return ra + r - va
def va_of(fo):
    for n, va, vs, ra, rs in secs:
        if ra <= fo < ra + rs: return BASE + va + fo - ra
md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)
def dis(vaddr, n=60):
    o = off(vaddr)
    for k, i in enumerate(md.disasm(d[o:o + 16 * n], vaddr)):
        if k >= n: break
        print('%x: %-24s %s %s' % (i.address, i.bytes.hex(), i.mnemonic, i.op_str))
if __name__ == '__main__':
    if sys.argv[1] == 'secs':
        for s in secs: print(s)
    elif sys.argv[1] == 'q':
        a = int(sys.argv[2], 16); print(hex(struct.unpack_from('<Q', d, off(a))[0]))
    else:
        dis(int(sys.argv[1], 16), int(sys.argv[2]) if len(sys.argv) > 2 else 60)
