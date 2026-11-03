"""Builds data/codex/drops-<game>.tsv: each enemy's item drops and their vanilla chance (no item discovery), from the
games' own params as dumped by tools/EnemyDrops (Dump): DSR/DS3 NpcParam -> ItemLotParam (rows chained id, id+1, ...
until a gap; each row is one roll: a slot's lotItemBasePoint over the row's total), placed enemies from the MSBs
(model + NpcParam row + CharaInitParam row); DS2 generatorparam -> generatorregistparam -> EnemyParam (modelId,
itemLotId, npcStatusId) and ItemLotParam2_Chr (each slot rolls on its own, itemWeight = percent).
Enemy names: data/codex/models.tsv titles plus Smithbox's character aliases. Item names are NOT here.
Usage: python build.py <dump dir> <alias dir> <models.tsv> <out dir>"""
import csv, json, os, re, sys
from collections import defaultdict, Counter

DUMP, ALIAS, MODELS, OUT, WIKI = sys.argv[1:6]
csv.field_size_limit(10**9)

def rows(path):
    with open(path, encoding='utf-8') as f:
        return list(csv.DictReader(f, delimiter='\t', quoting=csv.QUOTE_NONE))

def alias(name):
    return {e['ID']: e['Name'] for e in json.load(open(os.path.join(ALIAS, name), encoding='utf-8'))}

def rownames(name):
    p = os.path.join(ALIAS, name)
    if not os.path.exists(p): return {}
    return {e['ID']: (e['Entries'] or [''])[0] for e in json.load(open(p, encoding='utf-8'))['Entries']}

models = defaultdict(list)  # (game, key) -> titles
for r in rows(MODELS) if False else []: pass
with open(MODELS, encoding='utf-8') as f:
    for line in f:
        if line.startswith('#') or line.startswith('game\t'): continue
        p = line.rstrip('\n').split('\t')
        if len(p) < 5: continue
        game, title, chr_, _, init = p[:5]
        key = f'human {init}' if chr_ == 'human' else chr_
        models[(game, key)].append(title)

# The Codex's enemy, boss and NPC pages (title without its game suffix) and the wikis' redirects, to name Smithbox's aliases.
GAMEKEY = {'Dsr': 'dsr', 'Ds2': 'ds2', 'Ds3': 'ds3'}
def norm(t): return re.sub(r'[^a-z0-9]+', ' ', t.lower().replace("'", '')).strip()
def strip_game(t): return re.sub(r'\s*\((Dark Souls( II| III| Remastered)?|DS[123R]?|SotFS)\)\s*$', '', t, flags=re.I).strip()
wiki = defaultdict(dict)  # game -> norm -> title
for line in open(os.path.join(WIKI, 'wiki-titles.tsv'), encoding='utf-8'):
    src, g, kind, title = line.rstrip('\n').split('\t')
    if g in GAMEKEY: wiki[GAMEKEY[g]].setdefault(norm(strip_game(title)), strip_game(title))
redirect = {}
for src in ('fandom', 'ds2wikigg'):
    for line in open(os.path.join(WIKI, f'redirects-{src}.tsv'), encoding='utf-8'):
        p = line.rstrip('\n').split('\t')
        if len(p) == 2: redirect.setdefault(norm(strip_game(p[0])), norm(strip_game(p[1])))

def wiki_title(game, name):
    """The Codex page a Smithbox name is about: the same name, a redirect to one, or the longest page name it ends with."""
    pages = wiki[game]
    n = norm(re.sub(r'\s*\(.*?\)\s*$', '', name))
    for cand in (n, redirect.get(n)):
        if cand and cand in pages: return pages[cand]
    words = n.split()
    for i in range(1, len(words)):
        tail = ' '.join(words[i:])
        if tail in pages: return pages[tail]
        if redirect.get(tail) in pages: return pages[redirect[tail]]
    return None

def clean_map(n): return re.sub(r'\s*\(.*?\)\s*$', '', n).replace(' <-> ', ' to ').strip()

# The maps a player walks (test and cut maps left out), in our own words. DS2 takes Smithbox's names, untagged ones.
AREAS = {
    'dsr': {'m10_00_00_00': 'The Depths', 'm10_01_00_00': 'Undead Burg & Parish', 'm10_02_00_00': 'Firelink Shrine',
            'm11_00_00_00': 'Painted World of Ariamis', 'm12_00_00_01': 'Darkroot Garden & Basin', 'm12_01_00_00': 'Oolacile',
            'm13_00_00_00': 'The Catacombs', 'm13_01_00_00': 'Tomb of the Giants', 'm13_02_00_00': 'Ash Lake & the Great Hollow',
            'm14_00_00_00': 'Blighttown', 'm14_01_00_00': 'Demon Ruins & Lost Izalith', 'm15_00_00_00': "Sen's Fortress",
            'm15_01_00_00': 'Anor Londo', 'm16_00_00_00': 'New Londo Ruins', 'm17_00_00_00': "The Duke's Archives",
            'm18_00_00_00': 'Kiln of the First Flame', 'm18_01_00_00': 'Northern Undead Asylum'},
    'ds3': {'m30_00_00_00': 'High Wall of Lothric', 'm30_01_00_00': 'Lothric Castle', 'm31_00_00_00': 'Undead Settlement',
            'm32_00_00_00': 'Archdragon Peak', 'm33_00_00_00': 'Road of Sacrifices & Farron Keep', 'm34_01_00_00': 'Grand Archives',
            'm35_00_00_00': 'Cathedral of the Deep', 'm37_00_00_00': 'Irithyll of the Boreal Valley', 'm38_00_00_00': 'Catacombs of Carthus',
            'm39_00_00_00': 'Irithyll Dungeon', 'm40_00_00_00': 'Cemetery of Ash', 'm41_00_00_00': 'Kiln of the First Flame',
            'm45_00_00_00': 'Painted World of Ariandel', 'm50_00_00_00': 'The Dreg Heap', 'm51_00_00_00': 'The Ringed City',
            'm51_01_00_00': 'Filianore\'s Rest'},
}

def pct(x):
    s = f'{x:.2f}'.rstrip('0').rstrip('.')
    return s

CAT13 = {0: 'weapon', 0x10000000: 'armor', 0x20000000: 'ring', 0x40000000: 'goods'}

def ds13_lot_items(lots, start):
    """Every item a lot chain can give: (category, id, count, chance %, once)."""
    out = []
    lid = start
    while lid in lots:
        r = lots[lid]; k = list(r.keys())
        ids = [int(r[k[i]]) for i in range(1, 9)]
        cats = [int(r[k[i]]) & 0xFFFFFFFF for i in range(9, 17)]
        pts = [int(r[k[i]]) for i in range(17, 25)]
        flags = [int(r[k[i]]) for i in range(33, 41)]
        nums = [int(r[k[i]]) for i in range(44, 52)]
        total = sum(p for p in pts if p > 0)
        rowflag = int(r[k[41]])
        if total > 0:
            for i in range(8):
                if ids[i] <= 0 or pts[i] <= 0 or cats[i] not in CAT13: continue
                out.append((CAT13[cats[i]], ids[i], max(1, nums[i]), 100.0 * pts[i] / total, (flags[i] > 0 or rowflag > 0)))
        lid += 1
    return out

def build13(game, sb, lotcols):
    lots = {int(r['ID']): r for r in rows(f'{DUMP}/{game}/ItemLotParam.tsv')}
    npc = {int(r['ID']): r for r in rows(f'{DUMP}/{game}/NpcParam.tsv')}
    maps = AREAS[game]
    chars = alias(f'{sb}.json')
    placements = []  # (key, map, lots tuple)
    for r in rows(f'{DUMP}/{game}-msb.tsv'):
        if r['map'] not in maps: continue
        n = npc.get(int(r['npc']))
        if not n: continue
        key = r['model']
        if key == 'c0000':
            key = f"human {r['charainit']}"
        chain = tuple(int(n[c]) for c in lotcols if int(n[c]) > 0)
        placements.append((key, r['map'], chain))
    return placements, lambda chain: [it for l in chain for it in ds13_lot_items(lots, l)], maps, chars, rownames(f'{sb}-charainit.json')

def build2():
    enemies = {int(r['ID']): r for r in rows(f'{DUMP}/ds2/EnemyParam.tsv')}
    lots = {int(r['ID']): r for r in rows(f'{DUMP}/ds2/ItemLotParam2_Chr.tsv')}
    placements = []
    gdir = f'{DUMP}/ds2gen'
    for fn in sorted(os.listdir(gdir)):
        if not fn.startswith('generatorparam_'): continue
        m = fn[len('generatorparam_'):-4]
        reg = {int(r['ID']): int(r['EnemyId']) for r in rows(f'{gdir}/generatorregistparam_{m}.tsv')}
        for g in rows(f'{gdir}/{fn}'):
            e = enemies.get(reg.get(int(g['GeneratorRegistParam']), -1))
            if not e: continue
            model = int(e['modelId'])
            key = f'c{model:04d}'
            if model in (1, 0) or int(e['npcStatusId']) > 0 and model < 1000:
                key = f"human {e['npcStatusId']}"
            lot = int(g['itemId']) or int(e['itemLotId'])
            placements.append((key, m, (lot,) if lot > 0 else ()))
    def items(chain):
        out = []
        for l in chain:
            r = lots.get(l)
            if not r: continue
            for i in range(1, 11):
                iid, w = int(r[f'itemId{i}']), float(r[f'itemWeight{i}'])
                if w <= 0 or iid in (0, 60510000) or iid >= 0xFFFFFFF0: continue
                out.append((None, iid, max(1, int(r[f'itemNum{i}'])), min(100.0, w), False))
        return out
    maps = {e['ID']: e['Name'] for e in json.load(open(os.path.join(ALIAS, 'DS2S-maps.json'), encoding='utf-8')) if 'unused' not in e['Tags'] and e['Name']}
    return [p for p in placements if p[1] in maps], items, maps, alias('DS2S.json'), rownames('DS2S-nps.json')

def ds2_cat(iid):
    # DS2 item ids by range (ItemParam): weapons/shields 1-1.9M and 3M-11.9M, armor 11.9M..2xM, spells 3xM, rings 4xM, goods 5xM-6xM
    return ''  # the launcher's DS2 catalog resolves category from the id

def write(game, placements, items, maps, chars, people):
    by_key = defaultdict(list)
    for key, m, chain in placements:
        by_key[key].append((m, chain))
    out = []
    stats = Counter()
    untitled = []
    by_title = defaultdict(list)
    for key, pl in by_key.items():
        titles = list(models.get((game, key), []))
        a = chars.get(key) if not key.startswith('human') else people.get(key[6:])
        if a and not re.search(r'unused|placeholder|invisible', a, re.I):
            a = a.split(' - ')[0]
            t = wiki_title(game, a)
            if t and t not in titles: titles.append(t)
        per = [(m, {(c or '', i, n): (p, o) for c, i, n, p, o in items(chain)}) for m, chain in pl]
        if not any(d for _, d in per): stats['nodrops'] += 1; continue
        if not titles:
            stats['untitled'] += 1; untitled.append((key, len(pl), sum(len(d) for _, d in per))); continue
        for t in dict.fromkeys(titles): by_title[t] += per
    for t, per in sorted(by_title.items()):
        stats['titles'] += 1
        total = len(per)
        summary = {}
        for m, d in per:
            for k, (p, o) in d.items():
                s_ = summary.setdefault(k, {'p': [], 'maps': set(), 'once': True})
                s_['p'].append(p); s_['maps'].add(m); s_['once'] &= o
        allmaps = {m for m, _ in per}
        order = sorted(summary.items(), key=lambda kv: (-len(kv[1]['p']), -max(kv[1]['p']), kv[0][1]))
        for (c, i, n), s_ in order:
            areas = '' if s_['maps'] == allmaps else ', '.join(dict.fromkeys(clean_map(maps.get(m, m)) for m in sorted(s_['maps'])))
            out.append((t, c, i, n, pct(min(s_['p'])), pct(max(s_['p'])), f"{len(s_['p'])}/{total}", areas, 'once' if s_['once'] else ''))
    path = os.path.join(OUT, f'drops-{game}.tsv')
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        f.write('title\tcategory\titem\tcount\tchance\tchance_max\tcarriers\tareas\tonce\n')
        f.write(HEADER[game])
        for r in out: f.write('\t'.join(str(x) for x in r) + '\n')
    print(game, dict(stats), len(out), 'rows')
    print('  untitled', sorted(untitled, key=lambda x: -x[1])[:25])
    have = set(by_title)
    print('  wiki pages with drops', len([t for t in wiki[game].values() if t in have]), 'of', len(wiki[game]))

HEADER = {g: (
    f"# What each {name} enemy drops and the vanilla chance (no item discovery), from the game's own params, written by\n"
    "# tools/EnemyDrops (build.py). title: a data/codex/models.tsv title or Smithbox's character name. category: weapon,\n"
    "# armor, ring, goods (DS2: empty, the id says). chance..chance_max: percent per kill (a range when placements differ).\n"
    "# carriers: placed enemies that can drop it / all placed. areas: only when not every area's do (Smithbox map names).\n"
    "# once: a one-time drop. Item names are NOT here: the launcher reads them from the player's own game text.\n")
    for g, name in (('dsr', 'DARK SOULS REMASTERED'), ('ds2', 'DARK SOULS II: Scholar of the First Sin'), ('ds3', 'DARK SOULS III'))}

os.makedirs(OUT, exist_ok=True)
write('dsr', *build13('dsr', 'DS1R', [f'itemLotId_{i}' for i in range(1, 7)] + ['humanityLotId']))
write('ds3', *build13('ds3', 'DS3', [f'ItemLotId{i}' for i in range(1, 7)] + ['humanityLotId']))
write('ds2', *build2())
