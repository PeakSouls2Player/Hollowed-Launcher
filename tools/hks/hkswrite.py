"""Serializer for hksparse functions (round-trips DS3 c0000.hks byte-exact) + a chain-insert patch helper."""
import struct
import hksparse as h


def w_lstr(out, s):
    if s is None:
        out += struct.pack('>Q', 0)
    else:
        raw = s.encode('latin1') + b'\0'
        out += struct.pack('>Q', len(raw)) + raw


def write_fn(out, f):
    out += struct.pack('>IIBII', f.nup, f.npar, f.vararg, f.maxstack, f.unk)
    out += struct.pack('>I', len(f.code))
    while len(out) % 4: out += b'_'
    out += struct.pack('>%dI' % len(f.code), *f.code)
    out += struct.pack('>I', len(f.k))
    for t, v, _ in f.k:
        out.append(t)
        if t == 0: pass
        elif t == 1: out.append(1 if v else 0)
        elif t == 2: out += struct.pack('>Q', v)
        elif t == 3: out += struct.pack('>f', v)
        elif t == 4: w_lstr(out, v)
    out += struct.pack('>I', f.dbg)
    if f.dbg:
        out += struct.pack('>IIIII', len(f.lines), len(f.locs), len(f.upn), f.line0, f.line1)
        w_lstr(out, f.path); w_lstr(out, f.name)
        out += struct.pack('>%dI' % len(f.lines), *f.lines)
        for n, a, b in f.locs:
            w_lstr(out, n); out += struct.pack('>II', a, b)
        for n in f.upn: w_lstr(out, n)
    out += struct.pack('>I', len(f.fns))
    for c in f.fns: write_fn(out, c)


def write(orig, main, end):
    out = bytearray(orig[:main.start])
    write_fn(out, main)
    out += orig[end:]
    return bytes(out)


JUMPS = ('JMP', 'FORPREP', 'FORLOOP')
SKIPPERS = ('EQ', 'EQ_BK', 'LT', 'LT_BK', 'LE', 'LE_BK', 'TEST', 'TEST_R1', 'TESTSET', 'LOADBOOL')


def enc_eq(a, reg, kidx):
    assert kidx < 256 and reg < 256
    return (4 << 25) | (reg << 17) | ((0x100 | kidx) << 8) | a


def enc_jmp(sbx):
    return (28 << 25) | ((sbx + 0xFFFF) << 8)


def const_index(f, value):
    """Index of number constant `value` in f.k, appended if missing (must stay < 256 for an RK operand)."""
    for i, (t, v, _) in enumerate(f.k):
        if t == 3 and v == value: return i
    f.k.append((3, float(value), None))
    return len(f.k) - 1


def insert_pairs(f, at, reg, pairs):
    """Insert EQ A=1 R<reg> K(value) / JMP -> old target pairs before old pc `at`.
    pairs: [(value, old_target_pc)]. Jumps that targeted `at` now land on the new code."""
    prev = h.OPS[h.dec(f.code[at - 1])[0]] if at else None
    if prev in SKIPPERS: raise ValueError('%s: pc %d follows a conditional skip (%s)' % (f.name, at, prev))
    k = 2 * len(pairs)
    def m_pc(x): return x if x < at else x + k           # instruction position
    def m_tgt(x): return x if x <= at else x + k         # jump target: `at` = start of the new code
    new = []
    for pc, ins in enumerate(f.code):
        op, a, b, c, bx = h.dec(ins)
        if h.OPS[op] in JUMPS:
            t = pc + 1 + bx - 0xFFFF
            nt, npc = m_tgt(t), m_pc(pc)
            ins = (ins & ~(0x1FFFF << 8)) | ((nt - npc - 1 + 0xFFFF) << 8)
        new.append(ins)
    ins_code = []
    for j, (value, tgt) in enumerate(pairs):
        kidx = const_index(f, value)
        pc_eq = at + 2 * j
        ins_code.append(enc_eq(1, reg, kidx))
        ins_code.append(enc_jmp(m_tgt(tgt) - (pc_eq + 2)))
    f.code = new[:at] + ins_code + new[at:]
    line = f.lines[at] if at < len(f.lines) else f.lines[-1]
    f.lines = tuple(f.lines[:at]) + (line,) * k + tuple(f.lines[at:])
    f.locs = [(n, m_pc(s) if s != at else s, m_pc(e) if e != at else e) for n, s, e in f.locs]


def enc_loadk(a, bx):
    return (25 << 25) | (bx << 8) | a


def enc_eq_rr(a, reg, reg2):
    return (4 << 25) | (reg << 17) | (reg2 << 8) | a


def insert_cases(f, at, reg, pairs):
    """Like insert_pairs, but falls back to LOADK R<fresh> / EQ R<reg> R<fresh> / JMP when a new constant index does not
    fit an RK operand (>= 256). The fresh register is the old maxstack (never touched by vanilla code); maxstack += 1."""
    idx = [const_index(f, v) for v, _ in pairs]
    if all(i < 256 for i in idx):
        return insert_pairs(f, at, reg, pairs)
    prev = h.OPS[h.dec(f.code[at - 1])[0]] if at else None
    if prev in SKIPPERS: raise ValueError('%s: pc %d follows a conditional skip (%s)' % (f.name, at, prev))
    if not hasattr(f, 'fresh'):
        f.fresh = f.maxstack; f.maxstack += 1
        assert f.maxstack < 256
    k = 3 * len(pairs)
    def m_pc(x): return x if x < at else x + k
    def m_tgt(x): return x if x <= at else x + k
    new = []
    for pc, ins in enumerate(f.code):
        op, a, b, c, bx = h.dec(ins)
        if h.OPS[op] in JUMPS:
            t = pc + 1 + bx - 0xFFFF
            ins = (ins & ~(0x1FFFF << 8)) | ((m_tgt(t) - m_pc(pc) - 1 + 0xFFFF) << 8)
        new.append(ins)
    ins_code = []
    for j, ((value, tgt), kidx) in enumerate(zip(pairs, idx)):
        pc_jmp = at + 3 * j + 2
        ins_code += [enc_loadk(f.fresh, kidx), enc_eq_rr(1, reg, f.fresh), enc_jmp(m_tgt(tgt) - (pc_jmp + 1))]
    f.code = new[:at] + ins_code + new[at:]
    line = f.lines[at] if at < len(f.lines) else f.lines[-1]
    f.lines = tuple(f.lines[:at]) + (line,) * k + tuple(f.lines[at:])
    f.locs = [(n, m_pc(s) if s != at else s, m_pc(e) if e != at else e) for n, s, e in f.locs]


def enc_ggm(a, bx):
    return (91 << 25) | (bx << 8) | a


def enc_call_i(a, nargs, nres):
    return (2 << 25) | ((nargs + 1) << 17) | ((nres + 1) << 8) | a


def global_pair(f, name):
    """(GETGLOBAL_MEM constant index, the DATA word that follows it) as the function already uses them."""
    for pc, ins in enumerate(f.code):
        op, a, b, c, bx = h.dec(ins)
        if h.OPS[op] == 'GETGLOBAL_MEM' and f.k[bx][0] == 4 and f.k[bx][1] == name:
            assert h.OPS[h.dec(f.code[pc + 1])[0]] == 'DATA'
            return bx, f.code[pc + 1]
    raise ValueError('%s: no GETGLOBAL_MEM %s to copy' % (f.name, name))


GATE_LEN = 12


def insert_gated(f, at, reg, value, spfx, tgt):
    """Before old pc `at` (start of a category list on register `reg`), insert:
         if R<reg> == value and env(1116, spfx) == TRUE then goto old `tgt` end
       using three fresh registers (old maxstack .. +2; maxstack += 3), the function's own env / TRUE globals.
       env(1116, id) = has SpEffect id (vanilla: Demon's Scar 100580, rush 100260)."""
    prev = h.OPS[h.dec(f.code[at - 1])[0]] if at else None
    if prev in SKIPPERS: raise ValueError('%s: pc %d follows a conditional skip (%s)' % (f.name, at, prev))
    if not hasattr(f, 'fresh'):
        f.fresh = f.maxstack; f.maxstack += 3
        assert f.maxstack < 256
    r0 = f.fresh
    kv, k1116, ksp = const_index(f, value), const_index(f, 1116), const_index(f, spfx)
    env_k, env_data = global_pair(f, 'env'); true_k, true_data = global_pair(f, 'TRUE')
    k = GATE_LEN
    def m_pc(x): return x if x < at else x + k
    def m_tgt(x): return x if x <= at else x + k
    new = []
    for pc, ins in enumerate(f.code):
        op, a, b, c, bx = h.dec(ins)
        if h.OPS[op] in JUMPS:
            t = pc + 1 + bx - 0xFFFF
            ins = (ins & ~(0x1FFFF << 8)) | ((m_tgt(t) - m_pc(pc) - 1 + 0xFFFF) << 8)
        new.append(ins)
    after = at + k                     # new pc of the old list start
    code = [
        enc_loadk(r0 + 1, kv),         # 0
        enc_eq_rr(0, reg, r0 + 1),     # 1  equal -> skip 2
        None,                          # 2  JMP -> after
        enc_ggm(r0, env_k), env_data,  # 3, 4
        enc_loadk(r0 + 1, k1116),      # 5
        enc_loadk(r0 + 2, ksp),        # 6
        enc_call_i(r0, 2, 1),          # 7
        enc_ggm(r0 + 1, true_k), true_data,  # 8, 9
        enc_eq_rr(1, r0, r0 + 1),      # 10 not equal -> skip 11
        None,                          # 11 JMP -> target
    ]
    code[2] = enc_jmp(after - (at + 3))
    code[11] = enc_jmp(m_tgt(tgt) - (at + 12))
    assert len(code) == k
    f.code = new[:at] + code + new[at:]
    line = f.lines[at] if at < len(f.lines) else f.lines[-1]
    f.lines = tuple(f.lines[:at]) + (line,) * k + tuple(f.lines[at:])
    f.locs = [(n, m_pc(s) if s != at else s, m_pc(e) if e != at else e) for n, s, e in f.locs]
