"""Builds data/npcs/shops-<game>.tsv from the ShopLineupParam dumps (NpcShops dump ... with the item text argument, as
<dir>/dsr.tsv, ds2.tsv, ds3.tsv) and the wikis' Wares tables (fandom.jsonl, ds2wiki.jsonl: the gunzipped pages.jsonl.gz of
%LocalAppData%/DSCollection/wiki/fandom and ds2wikigg, in the same dir). Usage: python shops.py <dir>.
Item names stay out of the output (the launcher reads them from the player's game at run time)."""
import csv, re, sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import wikiwares as ww
sys.stdout.reconfigure(encoding='utf-8')

HERE = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'data', 'npcs')
REVIEW = os.path.join(HERE, 'review')
os.makedirs(REVIEW, exist_ok=True)

def dump(game):
    with open(os.path.join(HERE, f'{game}.tsv'), encoding='utf-8') as f:
        return list(csv.DictReader(f, delimiter='\t', quoting=csv.QUOTE_NONE))

CAT = {'Weapon': 'weapon', 'Ammo': 'ammo', 'Armor': 'armor', 'Ring': 'ring', 'Goods': 'goods', 'Spell': 'spell', 'Other': 'other'}

# ---------------------------------------------------------------------------------------------------------------
# Bosses (data/bosses/<game>.tsv ids) named in conditions.
BOSS = {
    'dsr': {'iron golem': 'iron-golem', 'ornstein and smough': 'ornstein-and-smough', 'gwyndolin': 'dark-sun-gwyndolin',
            'gwyn': 'gwyn-lord-of-cinder', 'artorias': 'knight-artorias'},
    'ds3': {'champion gundyr': 'champion-gundyr', 'dancer': 'dancer-of-the-boreal-valley', 'crystal sage': 'crystal-sage',
            'abyss watchers': 'abyss-watchers', 'oceiros': 'oceiros-the-consumed-king', 'vordt': 'vordt-of-the-boreal-valley',
            'old demon king': 'old-demon-king', 'dragonslayer armour': 'dragonslayer-armour', 'nameless king': 'nameless-king',
            'pontiff sulyvahn': 'pontiff-sulyvahn', 'aldrich': 'aldrich-devourer-of-gods', 'wolnir': 'high-lord-wolnir',
            'curse-rotted greatwood': 'curse-rotted-greatwood', 'deacons of the deep': 'deacons-of-the-deep',
            'twin princes': 'twin-princes', 'yhorm': 'yhorm-the-giant', 'soul of cinder': 'soul-of-cinder',
            'sister friede': 'sister-friede', 'slave knight gael': 'slave-knight-gael', 'demon prince': 'demon-prince',
            'darkeater midir': 'darkeater-midir', 'champion\'s gravetender': 'champions-gravetender', 'halflight': 'halflight-spear-of-the-church'},
}
BOSS_NAME = {
    'dsr': {'iron-golem': 'the Iron Golem', 'ornstein-and-smough': 'Ornstein and Smough', 'dark-sun-gwyndolin': 'Dark Sun Gwyndolin',
            'gwyn-lord-of-cinder': 'Gwyn, Lord of Cinder', 'knight-artorias': 'Knight Artorias'},
}

def ds2_bosses():
    rows = {}
    for line in open(os.path.join(OUT, '..', 'bosses', 'ds2.tsv'), encoding='utf-8').read().splitlines()[1:]:
        f = line.split('\t')
        if len(f) > 1 and not line.startswith('#'):
            rows[f[1]] = f[0]
    return rows

# ---------------------------------------------------------------------------------------------------------------

def price_of(game, r):
    if game == 'ds2':
        return round(int(r['item_price']) * float(r['priceRate']))
    v = int(r['value'])
    base = int(r['item_price']) if v < 0 else v
    if game == 'ds3':
        return round((base + int(r['value_Add'])) * float(r['value_Magnification']))
    return base

def stock_of(game, r):
    n = int(r['unitSales'] if game == 'ds2' else r['sellQuantity'])
    return -1 if n <= 0 else n

entries = {g: [] for g in ('dsr', 'ds2', 'ds3')}
def add(game, merchant, r, tier='', bosses=(), cost=None, price=None):
    item = int(r['saleItem'] if game == 'ds2' else r['equipId'])
    cat = CAT.get(r['item_cat'], '')
    if not cat:
        print(f'  ! {game} {merchant} row {r["row"]}: item {item} has no name in the game text, skipped')
        return
    if cost is None and game != 'ds2' and int(r.get('mtrl_item') or -1) > 0:
        cost = (int(r['mtrl_item']), int(r['mtrl_count']))
    entries[game].append(dict(merchant=merchant, row=int(r['row']), cat=cat, item=item,
                              price=price_of(game, r) if price is None else price, cost=cost, stock=stock_of(game, r),
                              tier=tier, bosses=list(bosses), name=r['item_name']))

# ---------------------------------------------------------------- DSR ------------------------------------------
DSR = [  # merchant, first row, last row
    ('undead-merchant-male', 1100, 1134), ('undead-merchant-female', 1200, 1220), ('andre', 1400, 1420),
    ('domhnall', 1500, 1584), ('patches', 1600, 1617), ('shiva', 1700, 1709), ('griggs', 2000, 2021),
    ('rickert', 2100, 2102), ('dusk', 2200, 2205), ('ingward', 2400, 2401), ('laurentius', 3000, 3004),
    ('eingyi', 3200, 3212), ('quelana', 3400, 3407), ('petrus', 4000, 4006), ('rhea', 4200, 4209),
    ('oswald', 4400, 4408), ('logan', 5000, 5022), ('crestfallen-merchant', 5300, 5329), ('kaathe', 6100, 6100),
    ('giant-blacksmith', 6200, 6221), ('vamos', 6300, 6310), ('chester', 6410, 6426), ('elizabeth', 6500, 6507),
    ('gough', 6600, 6611),
]
def dsr():
    for r in dump('dsr'):
        row = int(r['row'])
        m = next((m for m, a, b in DSR if a <= row <= b), None)
        if m is None:
            continue
        tier, bosses = '', []
        if m == 'domhnall':
            if 1550 <= row <= 1553: tier, bosses = 'After the Iron Golem is defeated', ['iron-golem']
            elif 1554 <= row <= 1561: tier, bosses = 'After Ornstein and Smough are defeated', ['ornstein-and-smough']
            elif 1562 <= row <= 1565: tier, bosses = 'After Dark Sun Gwyndolin is defeated', ['dark-sun-gwyndolin']
            elif 1566 <= row <= 1569: tier, bosses = 'After Gwyn, Lord of Cinder is defeated (NG+)', ['gwyn-lord-of-cinder']
            elif row == 1580: tier = 'Once he has moved to Firelink Shrine'
            elif 1581 <= row <= 1584: tier, bosses = 'After Knight Artorias is defeated', ['knight-artorias']
        elif m == 'griggs' and row >= 2020: tier = 'Once Big Hat Logan has left Firelink Shrine'
        elif m == 'logan' and row >= 5020: tier = 'Only at the Duke\'s Archives'
        add('dsr', m, r, tier, bosses)

# ---------------------------------------------------------------- DS3 ------------------------------------------
DS3 = [('yoel', 40000, 50100), ('ludleth', 30000, 30251), ('shrine-handmaid', 110000, 119999), ('greirat', 120000, 120303),
       ('orbeck', 130100, 130604), ('cornyx', 140000, 140401), ('karla', 150100, 150502), ('irina', 160000, 160502),
       ('patches', 200000, 200300), ('stone-humped-hag', 760000, 760005)]
DS3_TIERS = {  # by eventFlag_forRelease, for merchants whose own wiki sections don't say
    'greirat': {'70000150': 'After his first journey (Undead Settlement)', '70000153': 'After his first journey (Undead Settlement)',
                '70000151': 'After his second journey (Irithyll)', '70000152': 'After his third journey (Lothric Castle)'},
    'patches': {'70000400': 'After you tell him of one of Greirat\'s journeys', '70000401': 'After you tell him of Greirat\'s trip to Lothric Castle',
                '70000402': 'While Greirat is also at Firelink Shrine', '70000403': 'Once he has settled at Firelink Shrine'},
    'yoel': {'70000450': 'After Yoel has drawn out your true strength'},
    'orbeck': {'70000200': 'After giving him any scroll', '70000201': 'After giving him the Sage\'s Scroll', '70000202': 'After giving him the Golden Scroll',
               '70000203': 'After giving him Logan\'s Scroll', '70000204': 'After giving him the Crystal Scroll'},
    'cornyx': {'70000250': 'After giving him the Great Swamp Pyromancy Tome', '70000251': 'After giving him the Carthus Pyromancy Tome',
               '70000252': 'After giving him the Izalith Pyromancy Tome'},
}
# Handmaid: NPCs' ashes and deaths (eventFlag_forRelease), and what the ash forwards from that NPC's own tiers.
HANDMAID = {
    '70000110': ("After giving her Greirat's Ashes", 'greirat', ''), '70000175': ("After giving her Greirat's Ashes", 'greirat', '70000150'),
    '70000178': ("After giving her Greirat's Ashes", 'greirat', '70000150'), '70000176': ("After giving her Greirat's Ashes", 'greirat', '70000151'),
    '70000177': ("After giving her Greirat's Ashes", 'greirat', '70000152'),
    '70000111': ("After giving her Orbeck's Ashes", 'orbeck', ''), '70000225': ("After giving her Orbeck's Ashes", 'orbeck', '70000200'),
    '70000226': ("After giving her Orbeck's Ashes", 'orbeck', '70000201'), '70000227': ("After giving her Orbeck's Ashes", 'orbeck', '70000202'),
    '70000228': ("After giving her Orbeck's Ashes", 'orbeck', '70000203'), '70000229': ("After giving her Orbeck's Ashes", 'orbeck', '70000204'),
    '70000112': ("After giving her Cornyx's Ashes", 'cornyx', ''), '70000275': ("After giving her Cornyx's Ashes", 'cornyx', '70000250'),
    '70000276': ("After giving her Cornyx's Ashes", 'cornyx', '70000251'), '70000277': ("After giving her Cornyx's Ashes", 'cornyx', '70000252'),
    '70000113': ("After giving her Karla's Ashes", 'karla', ''), '70000325': ("After giving her Karla's Ashes", 'karla', '70000303'),
    '70000326': ("After giving her Karla's Ashes", 'karla', '70000302'), '70000327': ("After giving her Karla's Ashes", 'karla', '70000301'),
    '70000328': ("After giving her Karla's Ashes", 'karla', '70000300'),
    '70000114': ("After giving her Irina's Ashes", 'irina', ''), '70000375': ("After giving her Irina's Ashes", 'irina', '70000350'),
    '70000376': ("After giving her Irina's Ashes", 'irina', '70000351'), '70000377': ("After giving her Irina's Ashes", 'irina', '70000352'),
    '70000378': ("After giving her Irina's Ashes", 'irina', '70000353'),
    '70000115': ("After giving her Patches' Ashes", 'patches', ''), '70000425': ("After giving her Patches' Ashes", 'patches', '70000400'),
    '70000426': ("After giving her Patches' Ashes", 'patches', '70000401'), '70000427': ("After giving her Patches' Ashes", 'patches', '70000402'),
    '70000116': ('After Yoel of Londor dies', 'yoel', ''), '70000475': ('After Yoel of Londor dies, if he had drawn out your true strength', None, ''),
    '70000117': ("After giving her the Dreamchaser's Ashes and saying where they were found", None, ''),
    '70000118': ('After Aldrich is defeated, during Sirris\'s questline', None, ''),
    '70000119': ('After the Exile Watchdogs are defeated', None, ''),
    '70000120': ("After giving her the Captain's Ashes", None, ''), '70000132': ("After giving her the Captain's Ashes", None, ''),
    '70000121': ("After giving her the Old Woman's Ashes", None, ''), '70000133': ("After giving her the Old Woman's Ashes", None, ''),
    '1058': ('After Yuria of Londor dies', None, ''), '1138': ('After Sirris of the Sunless Realms dies or her questline ends', None, ''),
    '1358': ('After Anri of Astora dies or is defeated', None, ''), '13410202': ('After Lion Knight Albert is defeated', None, ''),
    '13410204': ('After Black Hand Kamui is defeated', None, ''), '1318': ('After Eygon of Carim dies or is defeated', None, ''),
    '1158': ('After Ringfinger Leonhard is defeated', None, ''), '1498': ('After Horace the Hushed is defeated', None, ''),
    '13800398': ('After Knight Slayer Tsorig is defeated', None, ''), '1238': ('After Orbeck of Vinheim dies', None, ''),
    '53700990': ('After obtaining the Ring of Favor', None, ''), '1818': ('After Amnesiac Lapp is killed', None, ''),
    '6321': ('After the Soul of Cinder is defeated', None, ''), '9210': ('After offering every Cinder of a Lord', None, ''),
}
HANDMAID_BOSS = {'9304': 'nameless-king', '9307': 'abyss-watchers', '9314': 'aldrich-devourer-of-gods', '9309': 'twin-princes',
                 '9320': 'champion-gundyr', '9300': 'dancer-of-the-boreal-valley', '9315': 'high-lord-wolnir', '9306': 'crystal-sage',
                 '9322': 'sister-friede', '6321': 'soul-of-cinder', '70000118': 'aldrich-devourer-of-gods'}
DS3_BOSS_TITLE = {'nameless-king': 'the Nameless King', 'abyss-watchers': 'the Abyss Watchers', 'aldrich-devourer-of-gods': 'Aldrich, Devourer of Gods',
                  'twin-princes': 'the Twin Princes', 'champion-gundyr': 'Champion Gundyr', 'dancer-of-the-boreal-valley': 'the Dancer of the Boreal Valley',
                  'high-lord-wolnir': 'High Lord Wolnir', 'crystal-sage': 'the Crystal Sage', 'sister-friede': 'Sister Friede', 'soul-of-cinder': 'the Soul of Cinder',
                  'oceiros-the-consumed-king': 'Oceiros, the Consumed King', 'vordt-of-the-boreal-valley': 'Vordt of the Boreal Valley',
                  'old-demon-king': 'the Old Demon King', 'dragonslayer-armour': 'the Dragonslayer Armour', 'pontiff-sulyvahn': 'Pontiff Sulyvahn',
                  'curse-rotted-greatwood': 'the Curse-rotted Greatwood', 'deacons-of-the-deep': 'the Deacons of the Deep', 'yhorm-the-giant': 'Yhorm the Giant',
                  'slave-knight-gael': 'Slave Knight Gael', 'demon-prince': 'the Demon Prince', 'darkeater-midir': 'Darkeater Midir'}
LUDLETH = {'Champion Gundyr': 'champion-gundyr', 'Dancer': 'dancer-of-the-boreal-valley', 'Crystal Sage': 'crystal-sage', 'Abyss Watchers': 'abyss-watchers',
           'Oceiros': 'oceiros-the-consumed-king', 'Vordt': 'vordt-of-the-boreal-valley', 'Old Demon King': 'old-demon-king',
           'Dragonslayer Armour': 'dragonslayer-armour', 'Nameless King': 'nameless-king', 'Pontiff Sulyvahn': 'pontiff-sulyvahn',
           'Aldrich': 'aldrich-devourer-of-gods', 'Wolnir': 'high-lord-wolnir', 'Curse-rotted Greatwood': 'curse-rotted-greatwood',
           'Deacons of the Deep': 'deacons-of-the-deep', 'Twin Princes': 'twin-princes', 'Yhorm': 'yhorm-the-giant', 'Soul of Cinder': 'soul-of-cinder',
           'Sister Friede': 'sister-friede', 'Slave Knight Gael': 'slave-knight-gael', 'Demon Prince': 'demon-prince', 'Darkeater Midir': 'darkeater-midir',
           'Rosaria': None, 'Demon': None, 'Stray Demon': None}

def ds3():
    rows = dump('ds3')
    fandom = ww.load(os.path.join(HERE, 'fandom.jsonl'))
    wiki = {m: ww.rows(fandom.get(t, '')) for m, t in [('orbeck', 'Orbeck of Vinheim'), ('karla', 'Karla'), ('irina', 'Irina of Carim'),
                                                         ('cornyx', 'Cornyx of the Great Swamp'), ('greirat', 'Greirat of the Undead Settlement'),
                                                         ('shrine-handmaid', 'Shrine Handmaid')]}
    own_tier = {}  # (merchant, release flag) -> tier text, from the NPC's own section headings
    for r in rows:
        row = int(r['row'])
        m = next((m for m, a, b in DS3 if a <= row <= b), None)
        if m is None or not r['item_name']:
            continue
        rel = r['eventFlag_forRelease']
        tier, bosses = '', []
        if m in ('karla', 'irina') and rel != '-1':
            hits = wiki[m].get(ww.norm(r['item_name']), [])
            section = next((h for h, *_ in hits if h and h != 'Default'), '')
            tier = f'After giving {"her" } the {section}' if section else ''
            tier = tier.replace('the Londor', 'the Londor').replace('the Quelana', 'the Quelana')
        elif rel in DS3_TIERS.get(m, {}):
            tier = DS3_TIERS[m][rel]
        if m in ('greirat', 'orbeck', 'cornyx', 'karla', 'irina', 'patches', 'yoel') and rel != '-1':
            own_tier[(m, rel)] = tier
        if m == 'ludleth':
            boss = r['name'].split(' - ')[1]
            bid = LUDLETH.get(boss)
            tier = ''
            add('ds3', m, r, tier, [bid] if bid else [])
            continue
        if m == 'shrine-handmaid':
            parts = r['name'].split(' - ')
            if len(parts) >= 3 and parts[1].endswith('Ashes'):
                ash = parts[1].replace('Dreamchaser Ashes', "Dreamchaser's Ashes")
                tier = f"After giving her the {ash}"
            elif row >= 119900:
                tier = 'In the Untended Graves'
                if rel in HANDMAID_BOSS:
                    bosses = [HANDMAID_BOSS[rel]]
                    tier = 'In the Untended Graves, after the Abyss Watchers are defeated'
            elif rel in HANDMAID_BOSS and rel not in ('6321', '70000118'):
                bosses = [HANDMAID_BOSS[rel]]
                tier = f'After {DS3_BOSS_TITLE[bosses[0]]} {"are" if DS3_BOSS_TITLE[bosses[0]].startswith("the ") and DS3_BOSS_TITLE[bosses[0]].endswith("s") else "is"} defeated'
            elif rel in HANDMAID:
                text, npc, sub = HANDMAID[rel]
                tier = text
                if rel in HANDMAID_BOSS:
                    bosses = [HANDMAID_BOSS[rel]]
                if npc and sub:
                    tier = (text, npc, sub)  # filled in once the NPC's own tiers are known
            elif row >= 119900:
                tier = 'In the Untended Graves'
                if rel in HANDMAID_BOSS:
                    bosses = [HANDMAID_BOSS[rel]]
                    tier = 'In the Untended Graves, after the Abyss Watchers are defeated'
            elif rel not in ('-1', '70000125', '70000128', '70000129', '70000130', '70000131', '70000126', '70000127'):
                print('  ? handmaid', row, rel, r['item_name'])
        add('ds3', m, r, tier, bosses)
    # Forwarded tiers: "After giving her Orbeck's Ashes" + "(once he had the Sage's Scroll)".
    for e in entries['ds3']:
        if isinstance(e['tier'], tuple):
            text, npc, sub = e['tier']
            own = DS3_TIERS.get(npc, {}).get(sub) or own_tier.get((npc, sub), '')
            own = re.sub(r'^After (giving him|giving her|you tell him|his) ', lambda mm: {'giving him': 'he had been given', 'giving her': 'she had been given',
                                                                                         'you tell him': 'he had heard', 'his': 'his'}[mm.group(1)] + ' ', own)
            e['tier'] = f'{text}, if {own[0].lower() + own[1:]}' if own else text
            e['tier'] = e['tier'].replace(', if his ', ', after his ').replace(', if after ', ', after ')
            e['tier'] = e['tier'].replace(', if while Greirat is also at Firelink Shrine', ', if Greirat had been at Firelink Shrine with him')

# ---------------------------------------------------------------- DS2 ------------------------------------------
DS2_ID = {'Merchant Hag Melentia': 'melentia', 'Blacksmith Lenigrast': 'lenigrast', 'Steady Hand McDuff': 'mcduff',
          'Lonesome Gavlan': 'gavlan', 'Stone Trader Chloanne': 'chloanne', 'Maughlin the Armourer': 'maughlin',
          'Rosabeth of Melfia': 'rosabeth', 'Straid of Olaphis': 'straid', 'Carhillion of the Fold': 'carhillion',
          'Licia of Lindeldt': 'licia', 'Felkin the Outcast': 'felkin', 'Royal Sorcerer Navlaan': 'navlaan',
          'Weaponsmith Ornifex': 'ornifex', 'Darkdiver Grandahl': 'grandahl', 'Laddersmith Gilligan': 'gilligan',
          'Blue Sentinel Targray': 'targray', 'Magerold of Lanafir': 'magerold', 'Chancellor Wellager': 'wellager',
          'Cromwell the Pardoner': 'cromwell', 'Head of Vengarl': 'vengarl', 'Sweet Shalquoir': 'shalquoir',
          'Titchy Gren': 'gren', 'Grave Warden Agdayne': 'agdayne', 'The Rat King': 'rat-king'}
DS2_WIKI = {'maughlin': 'Maughlin the Armorer', 'vengarl': 'Vengarl of Forossa'}

def ds2():
    rows = dump('ds2')
    pages = ww.load(os.path.join(HERE, 'ds2wiki.jsonl'))
    bosses = {k.lower(): v for k, v in ds2_bosses().items()}
    wiki = {}
    seen = set()
    for r in rows:
        m = re.match(r'^\[(.*?)(?: - (.*?))?\] ', r['name'])
        if not m or m.group(1) not in DS2_ID or not r['item_name']:
            continue
        merchant = DS2_ID[m.group(1)]
        cond = m.group(2) or ''
        rate = float(r['priceRate'])
        if rate == 0:
            continue  # Ornifex's free first trade: the same items again at no cost
        soul = int(r['saleFlagItem'])
        key = (merchant, int(r['saleItem']), soul)
        if key in seen:
            continue  # the same item re-listed under another story flag
        seen.add(key)
        if merchant not in wiki:
            title = DS2_WIKI.get(merchant, m.group(1))
            wiki[merchant] = ww.rows(pages.get(title, ''))
        hits = wiki[merchant].get(ww.norm(r['item_name']), [])
        req = next((q for *_, q in hits if q), '')
        tier, bs = '', []
        if soul > 0:
            tier = ''
            boss_name = cond.replace('- ', ', ').replace(' Soul', '').replace('Soul of ', '')
        elif cond:
            tier, bs = ds2_tier(merchant, cond, req)
        add('ds2', merchant, r, tier, bs[:1], cost=(soul, 1) if soul > 0 else None)
        entries['ds2'][-1]['wiki'] = req

DS2_COND = {
    'Velstadt': ('After defeating Velstadt, the Royal Aegis', ['velstadt-the-royal-aegis']),
    'Looking Glass Knight': ('After defeating the Looking Glass Knight', ['looking-glass-knight']),
    'Old Iron King': ('After defeating the Old Iron King', ['old-iron-king']),
    'Nashandra': ('After defeating Nashandra', ['nashandra']),
    'Lost Sinner': ('After defeating the Lost Sinner', ['the-lost-sinner']),
    'Smelter Demon': ('After defeating the Smelter Demon', ['smelter-demon']),
    'Thorne Defenders': ('After defeating the Throne Watcher and Defender', ['throne-watcher-and-defender']),
    'Burnt Ivory King, 50 Loyce Souls': ('After defeating the Burnt Ivory King, with 50 Loyce souls given to Alsanna', ['burnt-ivory-king']),
    'Fume Knight': ('After defeating the Fume Knight', ['fume-knight']),
    'Sir Alonne': ('After defeating Sir Alonne', ['sir-alonne']),
    'Skeleton Lords': ('After defeating the Skeleton Lords', ['skeleton-lords']),
    'Royal Rat Authority, Royal Rat Vanguard': ('After defeating the Royal Rat Vanguard and Royal Rat Authority', ['royal-rat-vanguard', 'royal-rat-authority']),
    '1000 Souls': ('After spending 1,000 souls with him', []),
    '15000 Souls': ('After spending 15,000 souls with him', []),
    '15000 Souls, NG+2': ('After spending 15,000 souls with him, in NG+2 and later', []),
    '15000 Souls, NG+3': ('After spending 15,000 souls with him, in NG+3 and later', []),
    'Harvest Valley': ('At Harvest Valley', []),
    "No-man's Wharf": ("At No-man's Wharf", []),
    'Doors of Pharros': ('At the Doors of Pharros', []),
    'Forest of Fallen Giants': ('Until she moves to Majula', []),
    'Shrine of Winter': ('Once the Shrine of Winter has opened', []),
    'NG+': ('In NG+ and later', []), 'NG+2': ('In NG+2 and later', []),
}

def ds2_tier(merchant, cond, req):
    """The unlock line for a DS2 row whose Smithbox name carries a condition ("[Melentia - Mild Mannered Pate]"), and its bosses."""
    if merchant == 'gilligan':
        return '', []  # the same ladders in Majula and at Earthen Peak
    if cond == 'Majula':
        return 'Once she has moved to Majula', []
    if cond in DS2_COND:
        return DS2_COND[cond]
    m = re.fullmatch(r'(\d) Forlorn', cond)
    if m:
        n = int(m.group(1))
        return f'After killing {n} Forlorn invader{"s" if n > 1 else ""}', []
    if cond == 'Unknown Event':
        return (plain_req(req) if req else 'Later in the story'), []
    if re.fullmatch(r"[A-Z][\w' -]+", cond):
        return f'After {cond} dies', []  # an NPC: their gear goes on sale once they are gone
    print('  ? ds2 condition', merchant, cond)
    return cond, []

def plain_req(req):
    req = re.sub(r'\s+', ' ', req).strip().rstrip('.')
    req = re.sub(r'^Defeat (the )?', lambda m: 'After defeating ' + (m.group(1) or ''), req)
    req = re.sub(r'^Kill ', 'After killing ', req)
    return req[0].upper() + req[1:] if req else req


def missing_ds2():
    pages = ww.load(os.path.join(HERE, 'ds2wiki.jsonl'))
    for merchant in sorted({e['merchant'] for e in entries['ds2']}):
        title = DS2_WIKI.get(merchant) or next(k for k, v in DS2_ID.items() if v == merchant)
        w = ww.rows(pages.get(title, ''))
        miss = [e for e in entries['ds2'] if e['merchant'] == merchant and ww.norm(e['name']) not in w]
        if miss:
            print(merchant, len(w), '->', ', '.join(f"{e['name']}({e['row']})" for e in miss))

HEADER = '''# What {title} merchants sell, from the game's ShopLineupParam ({source}), written by tools/NpcShops + a one-off script
# (rows mapped to merchants by Smithbox's row names and row ranges; unlock lines in our own words, checked against the
# wikis' Wares tables). Item and cost names are NOT here: the launcher reads them from the player's own game text.
# merchant: data/npcs/merchants.tsv id. category: weapon, ammo, armor, ring, goods, spell (the game text's category).
# price: souls (0 = free). cost_item/cost_count: a trade's other cost, a goods id (boss soul), or empty.
# stock: how many before it sells out, -1 = unlimited. unlock: when it goes on sale, empty = from the start.
# bosses: data/bosses/{game}.tsv ids that must be felled first (the launcher marks the line locked until then).
'''
SOURCES = {'dsr': 'param/GameParam/GameParam.parambnd.dcx', 'ds2': 'Game/enc_regulation.bnd.dcx', 'ds3': 'Game/Data0.bdt'}
TITLES = {'dsr': 'DARK SOULS REMASTERED', 'ds2': 'DARK SOULS II: Scholar of the First Sin', 'ds3': 'DARK SOULS III'}

def write():
    for game, es in entries.items():
        path = os.path.join(OUT, f'shops-{game}.tsv')
        with open(path, 'w', encoding='utf-8', newline='\n') as f:
            f.write('\t'.join(['merchant', 'row', 'category', 'item', 'price', 'cost_item', 'cost_count', 'stock', 'unlock', 'bosses']) + '\n')
            f.write(HEADER.format(title=TITLES[game], source=SOURCES[game], game=game))
            for e in es:
                cost = e['cost'] or ('', '')
                f.write('\t'.join(str(x) for x in (e['merchant'], e['row'], e['cat'], e['item'], e['price'], cost[0], cost[1] if cost[0] != '' else '',
                                                    e['stock'], e['tier'], ' '.join(b for b in e['bosses'] if b))) + '\n')
        print('wrote', path)

if __name__ == '__main__':
    dsr(); ds3(); ds2(); missing_ds2(); write()
    for game, es in entries.items():
        with open(os.path.join(REVIEW, f'{game}.txt'), 'w', encoding='utf-8') as f:
            for e in es:
                f.write(f"{e['merchant']:<22} {e['row']:>9} {e['cat']:<7} {e['price']:>7} {str(e['cost'] or ''):<16} {e['stock']:>3}  {e['name'][:34]:<34} | {e['tier']} {e['bosses'] or ''} {('~ ' + e.get('wiki','')[:60]) if e.get('wiki') else ''}\n")
        print(game, len(es), 'entries,', len({e['merchant'] for e in es}), 'merchants')
