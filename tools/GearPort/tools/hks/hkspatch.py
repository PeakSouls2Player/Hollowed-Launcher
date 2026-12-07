"""Adds spAtkCategories to DS3 c0000.hks's hard-coded category lists, surgically: each new category gets its own
EQ / JMP pair (or LOADK / EQ / JMP) in front of the list, jumping where the list's model member (178 = casting, 137 =
twinblade) jumps. Every vanilla comparison, jump and target stays; vanilla categories take exactly the same path.
Usage: py hkspatch.py IN OUT --cast 300[,301] [--twin 300]
       py hkspatch.py IN OUT --gate 137:100990   (2026-12-03 pkg2: category 137 joins every casting list only while the
       player has SpEffect 100990, a resident effect of the casting twinblade; 137 itself keeps every vanilla path)
       py hkspatch.py IN OUT --gate 137:100990,150:100991 --gate-skip 150:IsEnableGuard   (2026-12-03 queue: several gates;
       --gate-skip CAT:FUNCTION[+FUNCTION] leaves that gate out of the named functions, e.g. the Sanctum Shield (medium-shield
       category 150) casts but keeps its L1 guard)"""
import sys, argparse, hashlib
import hksparse as h, hkswrite as w, hkschains as hc

CAST = [178.0, 207.0, 217.0, 220.0, 234.0, 257.0]

ap = argparse.ArgumentParser()
ap.add_argument('src'); ap.add_argument('dst')
ap.add_argument('--cast', default=''); ap.add_argument('--twin', default=''); ap.add_argument('--gate', default=''); ap.add_argument('--gate-skip', default='')
a = ap.parse_args()
cast = [int(x) for x in a.cast.split(',') if x]; twin = [int(x) for x in a.twin.split(',') if x]
gates = [tuple(int(y) for y in x.split(':')) for x in a.gate.split(',') if x]
skip = {int(x.split(':')[0]): set(x.split(':')[1].split('+')) for x in a.gate_skip.split(',') if x}
b = open(a.src, 'rb').read()
main, end, _ = h.parse(b)
log = []
for p, f in h.walk(main):
    todo = []
    for st, reg, run in hc.chains(f):
        vals = [v for _, v, _, _ in run]
        for gate in (gates if 178.0 in vals else []):
            if f.name in skip.get(gate[0], ()): continue
            if not set(CAST[:5]) <= set(vals): raise SystemExit('%s pc %d: partial casting list %s' % (f.name, st, vals))
            pc, v, aa, tgt = next(r for r in run if r[1] == 178.0)
            assert aa == 1
            todo.append((st, reg, [('gate', tgt, gate)], 178.0, vals))
        for model, new in ((178.0, cast), (137.0, twin)):
            if not new or model not in vals: continue
            if model == 178.0 and not set(CAST[:5]) <= set(vals): raise SystemExit('%s pc %d: partial casting list %s' % (f.name, st, vals))
            pc, v, aa, tgt = next(r for r in run if r[1] == model)
            if aa != 1: raise SystemExit('%s pc %d: model %g is not an equal-jump' % (f.name, st, model))
            clash = [n for n in new if float(n) in vals]
            if clash: raise SystemExit('%s pc %d: %s already listed' % (f.name, st, clash))
            todo.append((st, reg, [(n, tgt) for n in new], model, vals))
    # several insertions at one list start: a later one aims at the target as it stands after the earlier ones
    added = {}
    for st, reg, pairs, model, vals in sorted(todo, key=lambda t: -t[0]):
        before = len(f.code)
        def T(t): return t + added.get(st, 0) if t > st else t
        if pairs[0][0] == 'gate': g = pairs[0][2]; w.insert_gated(f, st, reg, g[0], g[1], T(pairs[0][1])); pairs = [('%d if SpEffect %d' % g, pairs[0][1])]
        else: w.insert_cases(f, st, reg, [(n, T(x)) for n, x in pairs])
        added[st] = added.get(st, 0) + len(f.code) - before
        log.append('%-36s pc %4d R%-2d list %-40s + %s -> old pc %d (+%d instructions%s)' % (
            f.name, st, reg, ','.join('%g' % v for v in vals), ','.join(str(n) for n, _ in pairs), pairs[0][1],
            len(f.code) - before, ', fresh R%d' % f.fresh if hasattr(f, 'fresh') else ''))
out = w.write(b, main, end)
# self-check: re-parse, every chain of the source is still there with the same values, plus the new ones
m2, e2, _ = h.parse(out)
assert e2 == len(out) - (len(b) - end)
open(a.dst, 'wb').write(out)
print('\n'.join(log))
print('src %s %d B\ndst %s %d B' % (hashlib.sha256(b).hexdigest().upper(), len(b), hashlib.sha256(out).hexdigest().upper(), len(out)))
