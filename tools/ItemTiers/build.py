"""Builds data/items/item-tiers.tsv: every item of DSR, DS2 and DS3 with a tier (1-10, the area tiers of
data/difficulty/area-tiers.tsv) for where in its own game it can first be had, and a rarity (Common, Uncommon, Rare,
Unique, Boss) for how many a playthrough offers. Read-only over the games: it reads dumps written by tools/EnemyDrops
(params) and tools/ItemTiers (map placements), Smithbox's param row names (the lots' "[place] item" labels and item
names), and our own data files (area tiers, bonfires, bosses, merchants, shops).

Usage: py -3 build.py <dump dir> <Smithbox Assets/PARAM dir> <repo root>
See README.md for the dump steps and the rules."""
import csv, json, math, os, re, sys
from collections import defaultdict

DUMP, SB, REPO = sys.argv[1:4]
csv.field_size_limit(10**9)


def rows(path):
    with open(path, encoding='utf-8') as f:
        return list(csv.DictReader((l for l in f if not l.startswith('#')), delimiter='\t', quoting=csv.QUOTE_NONE))


def data(*p): return os.path.join(REPO, 'data', *p)


def rownames(game, param):
    p = os.path.join(SB, game, 'Param Row Names', 'English', f'{param}.json')
    return {e['ID']: (e['Entries'] or [''])[0] for e in json.load(open(p, encoding='utf-8'))['Entries']}


def norm(s): return re.sub(r'[^a-z0-9]+', ' ', s.lower().replace("'", '')).strip()


GAMES = {'dsr': 'DSR', 'ds2': 'DS2', 'ds3': 'DS3'}

# ---- areas and tiers -------------------------------------------------------------------------------------------
TIER = {g: {} for g in GAMES}
for r in rows(data('difficulty', 'area-tiers.tsv')):
    TIER[r['game'].lower()][r['area']] = int(r['tier'])

# Names the lots' labels, merchants' "where" lines and DS2's map names use for an area, and the few places the area
# table has no row for (DS2's memories and side paths: the tier of the area they are entered from or sit in).
ALIAS = {
    'dsr': {'Northern Undead Asylum': 'Undead Asylum', 'Asylum': 'Undead Asylum', 'Firelink': 'Firelink Shrine',
            'Painted World': 'Painted World of Ariamis', 'Catacombs': 'The Catacombs', 'The Depths': 'Depths',
            'Royal Garden': 'Sanctuary Garden', 'Oolacile': 'Oolacile Township', 'Valley of Drakes': 'New Londo Ruins',
            "Tomb of Giants": 'Tomb of the Giants', 'Blighttown swamp': 'Blighttown', 'The Duke\'s Archives': "Duke's Archives",
            'Great Hollow': 'The Great Hollow', 'Lower Undead Burg': 'Lower Undead Burg', 'Demon Ruins': 'Demon Ruins',
            'Anor Londo': 'Anor Londo', 'Undead Parish belfry': 'Undead Parish'},
    'ds3': {'Irithyll': 'Irithyll of the Boreal Valley', 'Ariandel': 'Painted World of Ariandel',
            'Dreg Heap': 'The Dreg Heap', 'Ringed City': 'The Ringed City', 'High Wall': 'High Wall of Lothric',
            "Filianore's Rest": 'The Ringed City', 'Lothric': 'Lothric Castle'},
    'ds2': {'Lost Bastille': 'The Lost Bastille', 'Brightstone Cove': 'Brightstone Cove Tseldora', 'Tseldora': 'Brightstone Cove Tseldora',
            'Eleum Loyce': 'Frozen Eleum Loyce', 'Shulva': 'Shulva, Sanctum City', 'Unseen Path to Heide': "Heide's Tower of Flame",
            'Path to Shaded Woods': 'Shaded Woods', 'Cathedral of Blue': "Heide's Tower of Flame", 'Gutter': 'The Gutter',
            'Undead Purgatory': "Huntsman's Copse", 'Ruined Fork Road': "Huntsman's Copse", "Lord's Private Chamber": 'Brightstone Cove Tseldora',
            'Shrine of Winter': 'Shaded Woods', "King's Passage": 'Drangleic Castle', 'Firelink Throne': "Dragon's Rest",
            'Chasm of the Abyss': 'Drangleic Castle', 'Dark Chasm of Old': 'Drangleic Castle'},
}
EXTRA_TIER = {'ds2': {"Giant's Memory": 7, 'Memory of Vammar': 7, 'Memory of Orro': 7, 'Memory of Jeigh': 7,
                      'Dragon Memories': 7, 'Brume Tower Upper Floor': 8}}
for g, d in EXTRA_TIER.items(): TIER[g].update(d)
AREA_BY_NORM = {g: {norm(a): a for a in TIER[g]} | {norm(k): v for k, v in ALIAS[g].items()} for g in GAMES}


def area_in(game, text):
    """The area a label names: the whole text, else its longest piece (split on ' - ', ',', '&', '(', '_'), else None."""
    if not text: return None
    t = text.replace('_NG+', '')
    if norm(t) in AREA_BY_NORM[game]: return AREA_BY_NORM[game][norm(t)]
    pieces = [p for p in re.split(r'\s+-\s+|,|&|\(|\)|\bthen\b', t) if p.strip()]
    for p in sorted(pieces, key=len, reverse=True):
        if norm(p) in AREA_BY_NORM[game]: return AREA_BY_NORM[game][norm(p)]
    # an area named inside the text ("in the Untended Graves", "his first journey (Undead Settlement)")
    best = None
    for n, a in AREA_BY_NORM[game].items():
        if len(n) > 4 and re.search(rf'\b{re.escape(n)}\b', norm(t)) and (best is None or len(n) > len(best[0])): best = (n, a)
    return best[1] if best else None


# DSR/DS3 maps and the areas in each (a map shared by several areas is split by the nearest bonfire).
MAP_AREAS = {
    'dsr': {'m10_00': ['Depths'], 'm10_01': ['Undead Burg', 'Undead Parish', 'Lower Undead Burg'], 'm10_02': ['Firelink Shrine'],
            'm11_00': ['Painted World of Ariamis'], 'm12_00': ['Darkroot Garden', 'Darkroot Basin'],
            'm12_01': ['Sanctuary Garden', 'Royal Wood', 'Oolacile Township', 'Chasm of the Abyss'], 'm13_00': ['The Catacombs'],
            'm13_01': ['Tomb of the Giants'], 'm13_02': ['The Great Hollow', 'Ash Lake'], 'm14_00': ['Blighttown', "Quelaag's Domain"],
            'm14_01': ['Demon Ruins', 'Lost Izalith'], 'm15_00': ["Sen's Fortress"], 'm15_01': ['Anor Londo'],
            'm16_00': ['New Londo Ruins', 'The Abyss'], 'm17_00': ["Duke's Archives", 'Crystal Cave'], 'm18_00': ['Kiln of the First Flame'],
            'm18_01': ['Undead Asylum']},
    'ds3': {'m30_00': ['High Wall of Lothric'], 'm30_01': ['Lothric Castle', "Consumed King's Garden"], 'm31_00': ['Undead Settlement'],
            'm32_00': ['Archdragon Peak'], 'm33_00': ['Road of Sacrifices', 'Farron Keep'], 'm34_01': ['Grand Archives'],
            'm35_00': ['Cathedral of the Deep'], 'm37_00': ['Irithyll of the Boreal Valley', 'Anor Londo'],
            'm38_00': ['Catacombs of Carthus', 'Smouldering Lake'], 'm39_00': ['Irithyll Dungeon', 'Profaned Capital'],
            'm40_00': ['Cemetery of Ash', 'Firelink Shrine', 'Untended Graves'], 'm41_00': ['Kiln of the First Flame'],
            'm45_00': ['Painted World of Ariandel'], 'm50_00': ['The Dreg Heap'], 'm51_00': ['The Ringed City'], 'm51_01': ['The Ringed City']},
}


def msb(game):
    return rows(os.path.join(DUMP, f'{game}-msb.tsv'))


def bonfire_points(game, placements):
    """(map, x, y, z, area) of every bonfire whose area we know."""
    ent = {}
    for r in placements:
        if r['kind'] == 'part' and r['entity'] not in ('', '0', '-1'):
            ent[int(r['entity'])] = (r['map'][:6], float(r['x']), float(r['y']), float(r['z']))
    pts = []
    if game == 'dsr':
        areas = {int(r['bonfire']): r['area'] for r in rows(data('difficulty', 'bonfires.tsv')) if r['game'] == 'DSR'}
        areas |= {int(r['bonfire']): r['area'] for r in rows(data('map', 'bonfire-areas.tsv')) if r['game'] == 'DSR'}
        for b, a in areas.items():
            if b - 1000 in ent: pts.append((*ent[b - 1000], AREA_BY_NORM['dsr'].get(norm(a), a)))
    else:
        warp = {int(r['ID']): int(r['bonfireEntityId']) for r in rows(os.path.join(DUMP, 'ds3', 'BonfireWarpParam.tsv'))}
        for r in rows(data('difficulty', 'bonfires.tsv')):
            if r['game'] == 'DS3' and warp.get(int(r['bonfire'])) in ent:
                pts.append((*ent[warp[int(r['bonfire'])]], r['area']))
    return pts


def place(game, mp, x, y, z, label, bonfires):
    """The area of a spot on map mp: the only one, the one its label names, else the nearest bonfire's."""
    cands = MAP_AREAS[game].get(mp[:6], [])
    if len(cands) == 1: return cands[0]
    named = area_in(game, label)
    if named in cands: return named
    near = [(math.dist((x, y, z), (bx, by, bz)), a) for m, bx, by, bz, a in bonfires if m == mp[:6] and a in cands]
    if near: return min(near)[1]
    return cands[0] if cands else None


# ---- items found ---------------------------------------------------------------------------------------------------
# A source: (game, kind, id) -> list of dicts {how, area, tier, copies (int or None = unlimited), chance, boss, src}
SOURCES = defaultdict(list)
CAT13 = {0: 'weapon', 0x10000000: 'armor', 0x20000000: 'ring', 0x40000000: 'goods'}
WEAPON_ROWS = {}
NAMES = {}


def base13(game, kind, iid):
    """The item's base row: weapons without level or infusion, armor without level."""
    if kind == 'weapon':
        rows_ = WEAPON_ROWS[game]
        for step in ((1000, 100) if game == 'dsr' else (10000, 100)):
            b = iid - iid % step
            if b in rows_: return b
        return iid - iid % 100
    if kind == 'armor' and game == 'dsr': return iid - iid % 100
    return iid


def lot13(lots, start):
    """(kind, id, count, chance %, once) for every item a DSR/DS3 lot chain (id, id+1, ... until a gap) can give."""
    out, lid = [], start
    while lid in lots:
        r = lots[lid]; k = list(r.keys())
        ids = [int(r[k[i]]) for i in range(1, 9)]
        cats = [int(r[k[i]]) & 0xFFFFFFFF for i in range(9, 17)]
        pts = [int(r[k[i]]) for i in range(17, 25)]
        flags = [int(r[k[i]]) for i in range(33, 41)]
        nums = [int(r[c]) for c in k if re.match(r'lotItemNum0?\d$', c, re.I)]
        total = sum(p for p in pts if p > 0)
        rowflag = int(r[k[41]])
        for i in range(8):
            if ids[i] <= 0 or pts[i] <= 0 or total <= 0 or cats[i] not in CAT13: continue
            out.append((CAT13[cats[i]], ids[i], max(1, nums[i]), 100.0 * pts[i] / total, flags[i] > 0 or rowflag > 0))
        lid += 1
    return out


def add(game, kind, iid, **src):
    if kind in ('weapon', 'armor', 'ring') and src.get('copies'): src['copies'] = 1
    if game in ('dsr', 'ds3'): iid = base13(game, kind, iid)
    else: kind = 'item'
    if src.get('area') and src.get('tier') is None: src['tier'] = TIER[game].get(src['area'])
    if src.get('tier') is None: return
    SOURCES[(game, kind, iid)].append(src)


BOSSES = {}  # game -> [(norm name, boss_id, area)]
BOSS_BY_ID = {}
for g in GAMES:
    BOSSES[g] = []
    for r in rows(data('bosses', f'{g}.tsv')):
        a = area_in(g, r['area']) or r['area']
        BOSSES[g].append((norm(r['name']), r['boss_id'], a, r['name']))
        BOSS_BY_ID[(g, r['boss_id'])] = (a, r['name'])


def boss_in(game, text):
    """The boss a label or soul name points at: (area, name) or None. Matches whole names, then shared words."""
    n = norm(re.sub(r'\b(soul of|soul|the|of|a)\b', ' ', text.lower()))
    if not n: return None
    for bn, bid, a, name in BOSSES[game]:
        if norm(text) == bn or norm(text) in bn and len(norm(text)) > 5 or bn in norm(text): return a, name
    words = set(n.split())
    best = None
    for bn, bid, a, name in BOSSES[game]:
        common = words & set(re.sub(r'\b(the|of|a|lord|knight|king)\b', ' ', bn).split())
        if common and (best is None or len(common) > best[0]): best = (len(common), a, name)
    return (best[1], best[2]) if best else None


def build13(game):
    sbg = {'dsr': 'DS1R', 'ds3': 'DS3'}[game]
    lots = {int(r['ID']): r for r in rows(os.path.join(DUMP, game, 'ItemLotParam.tsv'))}
    npc = {int(r['ID']): r for r in rows(os.path.join(DUMP, game, 'NpcParam.tsv'))}
    WEAPON_ROWS[game] = set(rownames(sbg, 'EquipParamWeapon'))
    names = rownames(sbg, 'ItemLotParam')
    pl = [r for r in msb(game) if r['map'][:6] in MAP_AREAS[game]]
    bonfires = bonfire_points(game, pl)
    seen = set()
    # treasure: each placed pickup once
    for r in pl:
        if r['kind'] != 'treasure' or not r['lots']: continue
        x, y, z = float(r['x']), float(r['y']), float(r['z'])
        for lot in map(int, r['lots'].split(',')):
            seen.add(lot)
            if SKIP_LABEL.search(names.get(lot, '')): continue
            area = place(game, r['map'], x, y, z, names.get(lot, ''), bonfires)
            for kind, iid, n, ch, once in lot13(lots, lot):
                add(game, kind, iid, how='found', area=area, copies=n if ch >= 99 else None if not once else n, chance=ch, src='treasure')
    # enemies: every placed enemy's lots; a one-time drop counts as a copy, a repeat drop by its chance
    lotcols = [c for c in next(iter(npc.values())) if re.match(r'(itemLotId_?\d|ItemLotId\d|humanityLotId)$', c)]
    drops = defaultdict(lambda: {'areas': defaultdict(int), 'chance': 0.0, 'once': True, 'n': 0, 'count': 1})
    for r in pl:
        if r['kind'] != 'enemy': continue
        n_ = npc.get(int(r['npc']))
        if not n_: continue
        x, y, z = float(r['x']), float(r['y']), float(r['z'])
        for c in lotcols:
            lot = int(n_[c])
            if lot <= 0: continue
            seen.add(lot)
            area = place(game, r['map'], x, y, z, names.get(lot, ''), bonfires)
            for kind, iid, n, ch, once in lot13(lots, lot):
                d = drops[(kind, iid, area)]
                d['chance'] = max(d['chance'], ch); d['once'] &= once; d['n'] += 1; d['count'] = max(d['count'], n)
    for (kind, iid, area), d in drops.items():
        if d['once']: add(game, kind, iid, how='dropped', area=area, copies=d['n'] * d['count'], chance=d['chance'], src='drop-once')
        else: add(game, kind, iid, how='dropped', area=area, copies=None, chance=d['chance'], src='drop')
    # events: lots no map places, given by bosses, NPCs and covenants; placed by their label
    for lot, label in names.items():
        if lot in seen or lot not in lots: continue
        m = re.match(r'\s*[\[(]([^\])]*)[\])]\s*(.*)', label)
        tag, item = (m.group(1), m.group(2)) if m else ('', label)
        if SKIP_LABEL.search(tag + ' ' + label): continue
        if game == 'dsr' and lot >= 2000000 and lot < 1000000000: continue  # enemy lots the maps do not place
        if game == 'ds3' and lot >= 6000000 and not tag: continue
        boss = None
        if tag.lower() == 'boss': boss = boss_in(game, item) or DS3_BOSS_LOTS.get(lot // 10 * 10)
        elif tag: boss = boss_in(game, tag) if not area_in(game, tag) else None
        if boss and boss[0] in TIER[game]:
            for kind, iid, n, ch, once in lot13(lots, lot):
                add(game, kind, iid, how='boss', area=boss[0], boss=boss[1], copies=n, chance=ch, src='boss')
            continue
        area = area_in(game, tag) if tag else None
        if area is None and game == 'ds3' and 3000000 <= lot < 5200000:
            mp = f'm{lot // 100000}_{(lot // 10000) % 10:02d}'
            area = (MAP_AREAS['ds3'].get(mp) or [None])[0]
        if area is None and game == 'dsr' and 1000000 <= lot < 1900000:
            mp = f'm{lot // 100000}_{(lot // 10000) % 10:02d}'
            area = (MAP_AREAS['dsr'].get(mp) or [None])[0]
        if area is None: area = NPC_AREA.get(game, {}).get(norm(tag.split(' - ')[0])) if tag else None
        if area is None: continue
        for kind, iid, n, ch, once in lot13(lots, lot):
            add(game, kind, iid, how='given', area=area, copies=n, chance=ch, src='event')
    NAMES[game] = {k: rownames(sbg, p) for k, p in (('weapon', 'EquipParamWeapon'), ('armor', 'EquipParamProtector'),
                                                    ('ring', 'EquipParamAccessory'), ('goods', 'EquipParamGoods'))}


SKIP_LABEL = re.compile(r'relief chest|snuggly|unused|tutorial|\btest\b|debug|\[unknown\]|^\(#|\(unk', re.I)

# DS3 boss lots without the boss's soul in them: the boss by the lot's group (the soul's lot is in the same ten).
DS3_BOSS_LOTS = {}
NPC_AREA = defaultdict(dict)


def build2():
    names = rownames('DS2S', 'ItemLotParam2_Other')
    other = {int(r['ID']): r for r in rows(os.path.join(DUMP, 'ds2', 'ItemLotParam2_Other.tsv'))}
    chr_ = {int(r['ID']): r for r in rows(os.path.join(DUMP, 'ds2', 'ItemLotParam2_Chr.tsv'))}
    enemies = {int(r['ID']): r for r in rows(os.path.join(DUMP, 'ds2', 'EnemyParam.tsv'))}
    mapname = {}
    for r in rows(data('difficulty', 'ds2-mapname.tsv')):
        i = int(r['id'])
        if i % 10000 == 0 and r['text'] not in ('(null)', ''): mapname[f'm{i // 1000000}_{(i // 10000) % 100:02d}'] = r['text']

    def lot2(r):
        for i in range(1, 11):
            iid, num = int(r[f'itemId{i}']), int(r[f'itemNum{i}'])
            w = float(r[f'itemWeight{i}'])
            if iid in (0, 10, 60510000) or iid >= 0xFFFFFFF0 or num <= 0 or w <= 0: continue
            yield iid, num, w

    def map_area(mp):
        a = mapname.get(mp)
        return AREA_BY_NORM['ds2'].get(norm(a), a) if a else None

    for lot, label in names.items():
        if lot not in other or '_NG+' in label: continue
        m = re.match(r'\s*\[([^\]]*)\]', label)
        tag = m.group(1) if m else ''
        if not tag or re.search(r'unknown|unused|^event$|^griant|ng\+|nothing', tag, re.I): continue
        if re.match(r'(Covenant|Gesture|Duel|Host|Gold|White|Red|Blue|Dark|Abyss|Dragon Spirit|Gray|Gold Shade|White Shade|Dyna)', tag):
            if not tag.startswith('Covenant'): continue
        src, boss, area = 'treasure', None, None
        if tag.startswith('Boss - '):
            b = boss_in('ds2', tag[7:])
            if b: area, boss, src = b[0], b[1], 'boss'
        elif tag.startswith('NPC - ') or tag.startswith('Event - '):
            area = area_in('ds2', tag[6:]) or NPC_AREA['ds2'].get(norm(tag.split(' - ')[1])); src = 'event'
        elif tag.startswith('Covenant - '):
            area = COVENANT_AREA_DS2.get(re.sub(r'\s+\d$', '', tag[11:])); src = 'event'
        else:
            area = area_in('ds2', tag)
        if area is None and 10000000 <= lot < 60000000:
            area = map_area(f'm{lot // 1000000}_{(lot // 10000) % 100:02d}')
        if area is None or area not in TIER['ds2']: continue
        for iid, num, w in lot2(other[lot]):
            add('ds2', 'item', iid, how={'boss': 'boss', 'event': 'given'}.get(src, 'found'), area=area, boss=boss, copies=num, chance=min(100.0, w), src=src)
    # enemies, from each map's generators
    gdir = os.path.join(DUMP, 'ds2gen')
    drops = defaultdict(lambda: {'chance': 0.0, 'n': 0})
    for fn in sorted(os.listdir(gdir)):
        if not fn.startswith('generatorparam_'): continue
        mp = fn[len('generatorparam_'):-4]
        area = map_area(mp[:6])
        if not area: continue
        reg = {int(r['ID']): int(r['EnemyId']) for r in rows(os.path.join(gdir, f'generatorregistparam_{mp}.tsv'))}
        for g in rows(os.path.join(gdir, fn)):
            e = enemies.get(reg.get(int(g['GeneratorRegistParam']), -1))
            if not e: continue
            lot = int(g['itemId']) or int(e['itemLotId'])
            if lot <= 0 or lot not in chr_: continue
            for iid, num, w in lot2(chr_[lot]):
                d = drops[(iid, area)]; d['chance'] = max(d['chance'], min(100.0, w)); d['n'] += 1
    for (iid, area), d in drops.items():
        # a sure drop is a person's (NPCs and invaders do not respawn), so it is one copy per placement
        if d['chance'] >= 100: add('ds2', 'item', iid, how='dropped', area=area, copies=d['n'], chance=100.0, src='drop-once')
        else: add('ds2', 'item', iid, how='dropped', area=area, copies=None, chance=d['chance'], src='drop')
    NAMES['ds2'] = {'item': rownames('DS2S', 'ItemParam')}


COVENANT_AREA_DS2 = {'Way of Blue': 'Majula', 'Heirs of the Sun': 'Forest of Fallen Giants', 'Blue Sentinels': "Heide's Tower of Flame",
                     'Brotherhood of Blood': 'Undead Crypt', 'Bell Keepers': 'Belfry Luna', 'Rat King': 'Grave of Saints',
                     'Dragon Remnants': 'Dragon Aerie', 'Company of Champions': 'Majula', 'Pilgrims of Dark': 'Drangleic Castle'}


def merchants_and_npcs():
    for r in rows(data('npcs', 'merchants.tsv')):
        a = area_in(r['game'], r['where'].split(',')[0]) or area_in(r['game'], r['where'])
        if a: NPC_AREA[r['game']][norm(r['name'])] = a; NPC_AREA[r['game']][norm(r['id'])] = a
    for r in rows(data('npcs', 'npcs.tsv')):
        g = r.get('game', '').lower()
        if g not in GAMES: continue
        a = area_in(g, r.get('first_met', '') or '')
        if a: NPC_AREA[g].setdefault(norm(r['npc']), a)
    # Smithbox labels say short names ("Siegmeyer of Catarina", "Andre"); merchants.tsv / npcs.tsv full ones.
    for g in GAMES:
        for n, a in list(NPC_AREA[g].items()):
            first = n.split(' ')[0]
            if len(first) > 3: NPC_AREA[g].setdefault(first, a)


def start_gear():
    """Class starting equipment and gifts: tier 1, as many copies as classes offer it (picked once, so Unique)."""
    for game, ids, kinds in (('dsr', range(2000, 2010), None), ('ds3', range(3000, 3010), None)):
        ci = {int(r['ID']): r for r in rows(os.path.join(DUMP, game, 'CharaInitParam.tsv'))}
        for cid in ids:
            r = ci.get(cid)
            if not r: continue
            for k, v in r.items():
                if not v or not re.match(r'(equip_(Wep|Subwep)_|equip_(Helm|Armer|Gaunt|Leg)$|equip_Accessory|equip_Spell_|item_\d|equip_(Arrow|Bolt|SubArrow|SubBolt)$)', k): continue
                iid = int(v)
                if iid <= 0: continue
                kind = ('weapon' if re.match(r'equip_(Wep|Subwep|Arrow|Bolt|SubArrow|SubBolt)', k) else 'armor' if re.match(r'equip_(Helm|Armer|Gaunt|Leg)', k)
                        else 'ring' if 'Accessory' in k else 'goods')
                add(game, kind, iid, how='start', area=None, tier=1, copies=1, chance=100.0, src='start')
    ps = {int(r['ID']): r for r in rows(os.path.join(DUMP, 'ds2', 'PlayerStatusParam.tsv'))}
    for cid in list(range(20, 120, 10)) + list(range(510, 580, 10)):
        r = ps.get(cid)
        if not r: continue
        for k, v in r.items():
            if not re.match(r'(beltItem\d+|spellSlotItem\d+|rightWeapon\d+|leftWeapon\d+|headArmor|bodyArmor|armArmor|legArmor|ringSlot\d+|item\d+|arrowItem\d*|boltItem\d*)$', k): continue
            iid = int(float(v or 0))
            if iid <= 0 or iid in (3400000,): continue
            add('ds2', 'item', iid, how='start', area=None, tier=1, copies=1, chance=100.0, src='start')


def shops():
    """Merchants: unlimited stock is Common; tier = the merchant's area, raised by the bosses or area the unlock names."""
    goods_tier_later = []
    for game in GAMES:
        where = {}
        for r in rows(data('npcs', 'merchants.tsv')):
            if r['game'] == game: where[r['id']] = (area_in(game, r['where'].split(',')[0]) or area_in(game, r['where']), r['name'])
        for r in rows(data('npcs', f'shops-{game}.tsv')):
            unlock = r['unlock']
            if re.search(r'NG\+', unlock): continue
            area, mname = where.get(r['merchant'], (None, r['merchant']))
            tier = TIER[game].get(area) if area else None
            if tier is None: continue
            for b in filter(None, r['bosses'].split(';') if r['bosses'] else []):
                ba = BOSS_BY_ID.get((game, b.strip()))
                if ba and ba[0] in TIER[game]: tier = max(tier, TIER[game][ba[0]])
            ua = area_in(game, unlock) if unlock else None
            if ua and ua in TIER[game]: tier = max(tier, TIER[game][ua])
            kind = {'weapon': 'weapon', 'ammo': 'weapon', 'armor': 'armor', 'ring': 'ring'}.get(r['category'], 'goods')
            stock = int(r['stock'] or -1)
            src = dict(how='sold', merchant=mname, area=area, tier=tier, copies=None if stock < 0 else stock, chance=100.0, src='shop')
            if r['cost_item']:
                src.update(how='traded', src='soul-trade', soul=(game, 'goods', int(r['cost_item'])))
            if unlock and 'shes' in unlock: goods_tier_later.append((game, kind, int(r['item']), src, unlock))
            else: add(game, kind, int(r['item']), **src)
    return goods_tier_later


COMMON_SOUL = re.compile(r"soul of (an? )?(lost undead|nameless soldier|proud (paladin|knight)|brave warrior|(great )?hero|weary warrior|"
                         r"unknown traveler|deserted corpse|venerable old hand|(great )?champion|seasoned warrior|intrepid hero|"
                         r"fire keeper)$|^(large|small|fading|light|faint) soul|fire keeper soul", re.I)


def is_boss_soul(game, kind, iid):
    """A boss's own soul by its name: "Soul of ...", "... Soul", a Lord Soul, the Iron Golem's core; never the
    common soul items (Soul of a Lost Undead, Soul of a Proud Paladin, ...)."""
    if kind not in ('goods', 'item'): return False
    n = NAMES[game].get(kind, {}).get(iid, '').strip()
    if not n or COMMON_SOUL.search(n): return False
    return bool(re.search(r'^soul of |soul$|^lord soul|bequeathed lord soul|core of an iron golem', n, re.I))


def ascension_dsr():
    """DSR boss weapons: rows whose ascension material set takes a boss soul (Giant Blacksmith / Vamos)."""
    sets = {}
    for r in rows(os.path.join(DUMP, 'dsr', 'EquipMtrlSetParam.tsv')):
        mats = [int(r[f'materialId0{i}']) for i in range(1, 6)]
        souls = [m for m in mats if is_boss_soul('dsr', 'goods', m)]
        if souls: sets[int(r['ID'])] = souls[0]
    out = {}
    for r in rows(os.path.join(DUMP, 'dsr', 'EquipParamWeapon.tsv')):
        s = sets.get(int(r['materialSetId']))
        if s: out[base13('dsr', 'weapon', int(r['ID']))] = s
    return out


# ---- run -----------------------------------------------------------------------------------------------------------
merchants_and_npcs()
build13('dsr')
build13('ds3')
build2()
start_gear()
later = shops()

# Ashes unlocks: the Shrine Handmaid's wares come with the ashes, so no earlier than the ashes.
def best_tier(key):
    s = [x['tier'] for x in SOURCES.get(key, []) if x.get('src') not in ('soul-trade',)]
    return min(s) if s else None
for game, kind, iid, src, unlock in later:
    m = re.search(r"(?:her|him) (?:the )?(.+?Ashes)", unlock)
    t = None
    if m:
        want = norm(m.group(1))
        for gid, gn in NAMES[game]['goods'].items():
            if norm(gn) == want: t = best_tier((game, 'goods', gid)); break
    src = dict(src); src['tier'] = max(src['tier'], t or src['tier'])
    add(game, kind, iid, **src)

# Boss souls: the soul's tier is its boss's; trades and ascensions made from it are Boss and no earlier than the soul.
for (game, kind, iid), srcs in list(SOURCES.items()):
    for s in srcs:
        if s.get('src') == 'soul-trade':
            st = best_tier(s['soul'])
            if st: s['tier'] = max(s['tier'], st)
asc = ascension_dsr()
for wid, soul in asc.items():
    st = best_tier(('dsr', 'goods', soul))
    if st: add('dsr', 'weapon', wid, how='ascended', area=None, tier=st, copies=1, chance=100.0, src='soul-trade')

RANK = ['Common', 'Uncommon', 'Rare', 'Unique', 'Boss']


def rarity(game, kind, iid, srcs):
    if is_boss_soul(game, kind, iid) and any(s['src'] == 'boss' for s in srcs): return 'Boss'
    # starting gear and gifts: picking a class gives one, whichever classes carry it
    starts = [s for s in srcs if s['src'] == 'start']
    if starts: srcs = [s for s in srcs if s['src'] != 'start'] + starts[:1]
    if srcs and all(s['src'] == 'soul-trade' for s in srcs): return 'Boss'
    if any(s['src'] == 'soul-trade' for s in srcs) and not any(s['src'] in ('shop', 'drop') for s in srcs): return 'Boss'
    best = 3
    copies = 0
    for s in srcs:
        if s['src'] == 'soul-trade': continue
        if s['copies'] is None:
            if s['src'] == 'shop': best = min(best, 0)
            else:
                c = s['chance']
                best = min(best, 0 if c >= 25 else 1 if c >= 5 else 2)
        else:
            copies += s['copies']
    if copies >= 10: best = min(best, 0)
    elif copies >= 4: best = min(best, 1)
    elif copies >= 2: best = min(best, 2)
    return RANK[best]


def tier_of(srcs):
    """Earliest tier, leaving out rare repeat drops (< 2 %) when anything else offers it."""
    main = [s for s in srcs if not (s['src'] == 'drop' and s['chance'] < 2)]
    pick = min(main or srcs, key=lambda s: (s['tier'], s['src'] == 'drop'))
    return pick


def how_text(game, s):
    a = s.get('area')
    return {
        'found': f'Found in {a}',
        'dropped': f"Dropped in {a} ({s['chance']:.3g}%)" if s.get('copies') is None else f'Dropped once in {a}',
        'given': f'Given in {a}',
        'boss': f"Reward for {s.get('boss')}" if s.get('boss') else f'Boss reward in {a}',
        'start': 'Starting equipment or gift',
        'sold': f"Sold by {s.get('merchant')}",
        'traded': f"Traded for a boss soul with {s.get('merchant')}",
        'ascended': 'Made from a boss soul by a blacksmith',
    }[s['how']]


out = []
for (game, kind, iid), srcs in SOURCES.items():
    pick = tier_of(srcs)
    out.append((game, kind, iid, pick['tier'], rarity(game, kind, iid, srcs), pick.get('area') or '', how_text(game, pick)))
out.sort(key=lambda r: (list(GAMES).index(r[0]), r[1], r[2]))

HEADER = """# DSCollection item tiers and rarity. GENERATED by tools/ItemTiers/build.py from the games' own item lots, map placements,
# class starting gear and ShopLineupParam (via data/npcs/shops-*.tsv); see tools/ItemTiers/README.md. Do not edit by hand.
# game: dsr / ds2 / ds3. kind: weapon, armor, ring, goods (spells are goods; arrows and bolts weapons); DS2: item (its
# ItemParam ids are unique across kinds). id: base row (DSR/DS3 weapons without level or infusion, DSR armor without level).
# tier: 1-10, the data/difficulty/area-tiers.tsv tier of the earliest area the item can be had in (a repeat drop under 2%
# only counts when nothing else offers it; a merchant's ware counts from its unlock: bosses, ashes, area; a boss-soul trade
# from its soul's boss). rarity: Boss = a boss soul, or made or traded from one; Common = sold without limit, a repeat
# drop of 25%+, or 10+ copies placed; Uncommon = a 5-25% drop or 4-9 copies; Rare = a drop under 5% or 2-3 copies;
# Unique = one per playthrough. area / how: the earliest source, in our own words. Items not listed have no known source
# (cut or unused rows); the launcher shows no tier for them.
"""
path = data('items', 'item-tiers.tsv')
with open(path, 'w', encoding='utf-8', newline='\n') as f:
    f.write(HEADER)
    f.write('game\tkind\tid\ttier\trarity\tarea\thow\n')
    for r in out: f.write('\t'.join(str(x) for x in r) + '\n')
from collections import Counter
for g in GAMES:
    mine = [r for r in out if r[0] == g]
    print(g, len(mine), 'items', dict(Counter(r[4] for r in mine)), 'tiers', dict(sorted(Counter(r[3] for r in mine).items())))
