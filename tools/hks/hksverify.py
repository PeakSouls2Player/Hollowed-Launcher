"""Independent check of a patched c0000.hks against its source: removing the inserted new-category comparisons (and
undoing the jump shifts) must give back every source function exactly (code, constants except appended numbers, debug
lines/locals, children, maxstack except +1 for a fresh register), and every inserted comparison must jump to the same
instruction as its model member (178 casting / 137 twinblade) in the same list.
Usage: py hksverify.py SRC PATCHED NEWCAT[,NEWCAT...]"""
import sys
import hksparse as h

src, dst = (open(p, 'rb').read() for p in sys.argv[1:3])
newcats = {float(x) for x in sys.argv[3].split(',')}
ms, es, _ = h.parse(src); md, ed, _ = h.parse(dst)
assert src[es:] == dst[ed:], 'trailer differs'
assert src[:ms.start] == dst[:md.start], 'header differs'
fs = list(h.walk(ms)); fd = list(h.walk(md))
assert len(fs) == len(fd)
changed = 0; inserted = 0
for (p, a), (_, b) in zip(fs, fd):
    assert a.name == b.name and a.npar == b.npar and a.nup == b.nup and a.vararg == b.vararg and a.unk == b.unk
    assert len(a.fns) == len(b.fns)
    assert b.k[:len(a.k)] == [(t, v, None) for t, v, _ in a.k] or [(t, v) for t, v, _ in b.k[:len(a.k)]] == [(t, v) for t, v, _ in a.k]
    extra = b.k[len(a.k):]
    assert all(t == 3 and v in newcats for t, v, _ in extra), (p, extra)
    if a.code == b.code:
        assert a.maxstack == b.maxstack and not extra and tuple(a.lines) == tuple(b.lines) and a.locs == b.locs
        continue
    changed += 1
    fresh = a.maxstack if b.maxstack == a.maxstack + 1 else None
    assert b.maxstack in (a.maxstack, a.maxstack + 1)
    # mark inserted instructions in b
    ins = [False] * len(b.code); groups = []
    pc = 0
    while pc < len(b.code):
        op, A, B, C, bx = h.dec(b.code[pc]); n = h.OPS[op]
        if n == 'EQ' and A == 1 and C & 0x100 and b.k[C & 0xFF][0] == 3 and b.k[C & 0xFF][1] in newcats and (C & 0xFF) >= len(a.k):
            groups.append((pc, 2, B, b.k[C & 0xFF][1])); ins[pc] = ins[pc + 1] = True; pc += 2; continue
        if fresh is not None and n == 'LOADK' and A == fresh:
            op2, A2, B2, C2, _ = h.dec(b.code[pc + 1])
            assert h.OPS[op2] == 'EQ' and A2 == 1 and C2 == fresh and b.k[bx][1] in newcats
            groups.append((pc, 3, B2, b.k[bx][1])); ins[pc] = ins[pc + 1] = ins[pc + 2] = True; pc += 3; continue
        pc += 1
    old_of_new = {}; o = 0
    for q in range(len(b.code)):
        if not ins[q]: old_of_new[q] = o; o += 1
    assert o == len(a.code), (p, o, len(a.code))
    def old_target(q):   # first non-inserted instruction at/after q, as an old pc
        while q < len(b.code) and ins[q]: q += 1
        return old_of_new.get(q, len(a.code))
    for q in range(len(b.code)):
        if ins[q]: continue
        x, y = a.code[old_of_new[q]], b.code[q]
        op = h.OPS[h.dec(y)[0]]
        if op in ('JMP', 'FORPREP', 'FORLOOP'):
            t_new = q + 1 + h.dec(y)[4] - 0xFFFF
            t_old = old_of_new[q] + 1 + h.dec(x)[4] - 0xFFFF
            assert old_target(t_new) == t_old and (x & ~(0x1FFFF << 8)) == (y & ~(0x1FFFF << 8)), (p, q)
        else:
            assert x == y, (p, q, hex(x), hex(y))
    # each inserted group: compare with its list's model member (the source chain starting at the same old pc)
    import hkschains as hc
    starts = {st: (reg, run) for st, reg, run in hc.chains(a)}
    for g, size, reg, val in groups:
        jq = g + size - 1
        t_new = jq + 1 + h.dec(b.code[jq])[4] - 0xFFFF
        st = old_target(g)
        reg0, run = starts[st]
        assert reg0 == reg, (p, g)
        vals = [r[1] for r in run]
        model = 178.0 if 178.0 in vals else 137.0
        mt = next(r[3] for r in run if r[1] == model)
        assert old_target(t_new) == mt, (p, g, old_target(t_new), mt)
        inserted += 1
        print('%-36s old pc %4d R%-2d %g joins [%s] -> old pc %d (as %g)' % (a.name, st, reg, val, ','.join('%g' % v for v in vals), mt, model))
    assert len(b.lines) == len(b.code)
print('OK: %d functions changed, %d comparisons inserted, all other %d functions identical' % (changed, inserted, len(fs) - changed))
