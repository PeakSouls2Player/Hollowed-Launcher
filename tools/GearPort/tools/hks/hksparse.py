"""Minimal reader for Havok Script (HKS, DS3 c0000.hks) bytecode: header, functions, constants.
Big-endian. Usage: py hksparse.py <file> [dump]"""
import struct, sys

OPS = ("GETFIELD TEST CALL_I CALL_C EQ EQ_BK GETGLOBAL MOVE SELF RETURN GETTABLE_S GETTABLE_N GETTABLE LOADBOOL "
       "TFORLOOP SETFIELD SETTABLE_S SETTABLE_S_BK SETTABLE_N SETTABLE_N_BK SETTABLE SETTABLE_BK TAILCALL_I TAILCALL_C "
       "TAILCALL_M LOADK LOADNIL SETGLOBAL JMP CALL_M CALL INTRINSIC_INDEX INTRINSIC_NEWINDEX INTRINSIC_SELF "
       "INTRINSIC_INDEX_LITERAL INTRINSIC_NEWINDEX_LITERAL INTRINSIC_SELF_LITERAL TAILCALL GETUPVAL SETUPVAL ADD ADD_BK "
       "SUB SUB_BK MUL MUL_BK DIV DIV_BK MOD MOD_BK POW POW_BK NEWTABLE UNM NOT LEN LT LT_BK LE LE_BK CONCAT TESTSET "
       "FORPREP FORLOOP SETLIST CLOSE CLOSURE VARARG TAILCALL_I_R1 CALL_I_R1 SETUPVAL_R1 TEST_R1 NOT_R1 GETFIELD_R1 "
       "SETFIELD_R1 NEWSTRUCT DATA SETSLOTN SETSLOTI SETSLOT SETSLOTS SETSLOTMT CHECKTYPE CHECKTYPES GETSLOT GETSLOTMT "
       "SELFSLOT SELFSLOTMT GETFIELD_MM CHECKTYPE_D GETSLOT_D GETGLOBAL_MEM").split()


class R:
    def __init__(s, b): s.b, s.p = b, 0
    def u8(s): v = s.b[s.p]; s.p += 1; return v
    def u32(s): v = struct.unpack_from('>I', s.b, s.p)[0]; s.p += 4; return v
    def u64(s): v = struct.unpack_from('>Q', s.b, s.p)[0]; s.p += 8; return v
    def f32(s): v = struct.unpack_from('>f', s.b, s.p)[0]; s.p += 4; return v
    def lstr(s):
        n = s.u64()
        if n == 0: return None
        v = s.b[s.p:s.p + n - 1].decode('latin1'); s.p += n; return v


class Fn:
    pass


def read_fn(r, depth=0):
    f = Fn()
    f.start = r.p
    f.nup = r.u32(); f.npar = r.u32(); f.vararg = r.u8(); f.maxstack = r.u32(); f.unk = r.u32()
    n = r.u32()
    r.p = (r.p + 3) & ~3
    f.code_off = r.p
    f.code = list(struct.unpack_from('>%dI' % n, r.b, r.p)); r.p += 4 * n
    nk = r.u32()
    f.k = []  # (type, value, offset of value)
    for _ in range(nk):
        t = r.u8(); off = r.p
        if t == 0: v = None
        elif t == 1: v = bool(r.u8())
        elif t == 2: v = r.u64()
        elif t == 3: v = r.f32()
        elif t == 4: v = r.lstr()
        else: raise ValueError('const type %d at %x' % (t, off))
        f.k.append((t, v, off))
    f.dbg = r.u32()
    f.name = None
    if f.dbg:
        nline = r.u32(); nloc = r.u32(); nupn = r.u32()
        f.line0 = r.u32(); f.line1 = r.u32()
        f.path = r.lstr(); f.name = r.lstr()
        f.lines = struct.unpack_from('>%dI' % nline, r.b, r.p); r.p += 4 * nline
        f.locs = []
        for _ in range(nloc): f.locs.append((r.lstr(), r.u32(), r.u32()))
        f.upn = [r.lstr() for _ in range(nupn)]
    nf = r.u32()
    f.fns = [read_fn(r, depth + 1) for _ in range(nf)]
    f.end = r.p
    return f


def parse(b):
    r = R(b)
    assert b[:5] == b'\x1bLuaQ'
    r.p = 14
    nt = r.u32()
    types = []
    for _ in range(nt):
        i = r.u32(); n = r.u32(); types.append((i, b[r.p:r.p + n - 1].decode())); r.p += n
    main = read_fn(r)
    return main, r.p, types


def dec(i):
    op = i >> 25
    a = i & 0xFF
    c = (i >> 8) & 0x1FF
    bb = (i >> 17) & 0xFF
    bx = (i >> 8) & 0x1FFFF
    return op, a, bb, c, bx


def walk(f, path='main'):
    yield path, f
    for j, c in enumerate(f.fns):
        yield from walk(c, '%s/%d' % (path, j))


if __name__ == '__main__':
    b = open(sys.argv[1], 'rb').read()
    main, end, types = parse(b)
    print('types', types)
    print('main fn end at %x of %x' % (end, len(b)))
    n = sum(1 for _ in walk(main))
    print('functions', n)
