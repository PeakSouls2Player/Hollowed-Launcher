"""Disassemble selected HKS functions. Usage: py hksdis.py <file> <name-or-path>..."""
import sys, hksparse as h


def kstr(f, i):
    if i >= len(f.k): return 'K?%d' % i
    t, v, _ = f.k[i]
    if t == 3: return ('%g' % v)
    if t == 4: return repr(v)
    return repr(v)


def rk(f, x):
    return ('K(%s)' % kstr(f, x & 0xFF)) if x & 0x100 else 'R%d' % x


def dis(f):
    out = []
    for pc, ins in enumerate(f.code):
        op, a, b, c, bx = h.dec(ins)
        name = h.OPS[op] if op < len(h.OPS) else 'OP%d' % op
        sbx = bx - 0xFFFF
        if name in ('GETGLOBAL', 'SETGLOBAL', 'LOADK', 'GETGLOBAL_MEM'):
            ex = '%s R%d %s' % (name, a, kstr(f, bx))
        elif name in ('JMP', 'FORPREP', 'FORLOOP'):
            ex = '%s R%d -> %d' % (name, a, pc + 1 + sbx)
        elif name.endswith('_BK'):
            ex = '%s A=%d K(%s) %s' % (name, a, kstr(f, b), rk(f, c))
        elif name in ('GETFIELD', 'GETFIELD_R1', 'SETFIELD', 'SETFIELD_R1', 'SELF'):
            ex = '%s A=%d B=%d %s' % (name, a, b, kstr(f, c & 0xFF) if name != 'SELF' else rk(f, c))
        else:
            ex = '%s A=%d B=%d C=%s' % (name, a, b, rk(f, c))
        out.append('%5d  %08x  %s' % (pc, ins, ex))
    return out


if __name__ == '__main__':
    b = open(sys.argv[1], 'rb').read()
    main, _, _ = h.parse(b)
    want = sys.argv[2:]
    for p, f in h.walk(main):
        if p in want or f.name in want:
            print('==== %s %s line %s params %d maxstack %d ncode %d' % (p, f.name, getattr(f, 'line0', '?'), f.npar, f.maxstack, len(f.code)))
            print('\n'.join(dis(f)))
