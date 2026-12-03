"""List every comparison chain (EQ reg,K(number) / JMP pairs on one register) in an HKS file that mentions a value
of interest. Usage: py hkschains.py <file> [values...]"""
import sys, hksparse as h


def chains(f):
    """Yield (start_pc, reg, [(pc, value, A, jmp_target)]) for runs of EQ-with-number-constant + JMP pairs."""
    code = f.code
    pc = 0
    while pc < len(code) - 1:
        run = []
        reg = None
        q = pc
        while q < len(code) - 1:
            op, a, b, c, bx = h.dec(code[q])
            op2, _, _, _, bx2 = h.dec(code[q + 1])
            if h.OPS[op] != 'EQ' or not (c & 0x100) or h.OPS[op2] != 'JMP': break
            k = f.k[c & 0xFF]
            if k[0] != 3: break
            if reg is not None and b != reg: break
            reg = b
            run.append((q, k[1], a, q + 2 + bx2 - 0xFFFF))
            q += 2
        if run:
            yield pc, reg, run
            pc = q
        else:
            pc += 1


if __name__ == '__main__':
    b = open(sys.argv[1], 'rb').read()
    want = set(float(x) for x in sys.argv[2:]) or {178.0}
    main, _, _ = h.parse(b)
    for p, f in h.walk(main):
        for st, reg, run in chains(f):
            vals = [r[1] for r in run]
            if want & set(vals):
                print('%-40s pc %4d R%d: %s' % (f.name, st, reg,
                      ' '.join('%g%s->%d' % (v, '=' if a == 1 else '!', t) for _, v, a, t in run)))
