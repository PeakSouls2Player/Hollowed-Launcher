"""Builds item-standard.tsv from groups.txt plus the param dumps (p/ds1, p/ds2, p/ds3).
Every named goods/ring/ammo row of the three games lands in exactly one standard (explicit group, soul value
ladder, or an automatic native/world row), so the migration never meets an unknown id."""
import csv, re, sys
from collections import defaultdict

S = sys.argv[1]
OUT = sys.argv[2]

def load(p):
    return list(csv.DictReader(open(f"{S}/p/{p}", encoding="utf-8"), delimiter="\t"))

def nm(s):
    return (s or "").strip()

# ---- native rows per game: id -> (name, kind, extra)
games = {"ds1": {}, "ds2": {}, "ds3": {}}
sp1 = {r["id"]: r for r in load("ds1/SpEffectParam.tsv")}
sp3 = {r["id"]: r for r in load("ds3/SpEffectParam.tsv")}
for r in load("ds1/EquipParamGoods.tsv"):
    i = int(r["id"])
    if 3000 <= i < 9000 or not nm(r["name"]) or nm(r["name"]).startswith(("dummy", "[Unused]")) or nm(r["name"]) in ("None",):
        continue
    if 9000 <= i < 9100 or 130 <= i <= 145:
        continue  # gestures and covenant-name rows: not inventory items
    soul = sp1.get(r["refId"], {}).get("soul", "0")
    games["ds1"][("goods", i)] = dict(name=nm(r["name"]), kind="goods", type=r["goodsType"], soul=int(float(soul or 0)), maxNum=r["maxNum"])
for r in load("ds1/EquipParamAccessory.tsv"):
    if nm(r["name"]):
        games["ds1"][("ring", int(r["id"]))] = dict(name=nm(r["name"]), kind="ring", type="", soul=0, maxNum="1")
for r in load("ds1/EquipParamWeapon.tsv"):
    i = int(r["id"])
    if 2000000 <= i < 2200000 and i % 1000 == 0 and "Ghost" not in r["name"] and nm(r["name"]):
        games["ds1"][("ammo", i)] = dict(name=nm(r["name"]), kind="ammo", type="", soul=0, maxNum="99")
for r in load("ds3/EquipParamGoods.tsv"):
    i = int(r["id"])
    n = nm(r["name"])
    if i >= 1000000 or i < 100 or 9000 <= i < 9100 or not n:
        continue  # spells (1M+), debug rows, gestures
    soul = sp3.get(r["refId_default"], {}).get("soul", "0")
    games["ds3"][("goods", i)] = dict(name=n, kind="goods", type=r["goodsType"], soul=int(float(soul or 0)), maxNum=r["maxNum"])
for r in load("ds3/EquipParamAccessory.tsv"):
    i = int(r["id"])
    if nm(r["name"]) and i < 900000:
        games["ds3"][("covenant" if i < 20000 else "ring", i)] = dict(name=nm(r["name"]), kind="covenant" if i < 20000 else "ring", type="", soul=0, maxNum="1")
for r in load("ds3/EquipParamWeapon.tsv"):
    i = int(r["id"])
    if 400000 <= i < 409000 and i % 100 == 0 and nm(r["name"]):
        games["ds3"][("ammo", i)] = dict(name=nm(r["name"]), kind="ammo", type="", soul=0, maxNum=r["maxArrowQuantity"])
for r in load("ds2/ItemParam.tsv"):
    i = int(r["id"])
    n = nm(r["name"])
    if not (40000000 <= i < 43000000 or 50000000 <= i < 63000000 or 64000000 <= i < 65000000 or 66000000 <= i < 67000000):
        continue
    if n in ("UNKNOWN", "Empty"):
        n = ""
    kind = "ring" if i < 43000000 else ("ammo" if 60760000 <= i <= 60960000 or i >= 66000000 else "goods")
    games["ds2"][(kind, i)] = dict(name=n, kind=kind, type=r["itemTypeParamId"], soul=0, maxNum=r["maxNum"])
# Echoes' DS1 ammo ports in DS2 carry no names in Smithbox's list; ids follow DS1's order (2000000 + 1000k -> 66000000 + 10000k)
for k, n in {0: "Standard Arrow", 1: "Large Arrow", 2: "Feather Arrow", 5: "Moonlight Arrow", 7: "Dragonslayer Arrow",
             8: "Gough's Great Arrow", 10: "Standard Bolt", 12: "Sniper Bolt"}.items():
    games["ds2"][("ammo", 66000000 + 10000 * k)] = dict(name=n + " (Echoes)", kind="ammo", type="", soul=0, maxNum="99")
for i in list(games["ds2"]):
    if not games["ds2"][i]["name"]:
        del games["ds2"][i]

# DS2 soul items: DS2's SpEffectParam is not in the regulation file, so values come from DS2's ladder, which reuses
# DS1's names (unverified against params: confidence medium)
ds2_soul = {"Fading Soul": 50, "Soul of a Lost Undead": 200, "Large Soul of a Lost Undead": 400, "Soul of a Nameless Soldier": 800,
            "Large Soul of a Nameless Soldier": 1000, "Soul of a Proud Knight": 2000, "Large Soul of a Proud Knight": 3000,
            "Soul of a Brave Warrior": 5000, "Large Soul of a Brave Warrior": 8000, "Soul of a Hero": 10000, "Soul of a Great Hero": 20000}
for i, g in games["ds2"].items():
    if g["name"] in ds2_soul:
        g["soul"] = ds2_soul[g["name"]]

by_name = {gm: defaultdict(list) for gm in games}
for gm, rows in games.items():
    for i, g in rows.items():
        by_name[gm][g["name"].lower()].append(i)

used = {gm: {} for gm in games}
out = []
COLS = ["std_id", "std_name", "category", "rule", "game", "native_id", "native_name", "native_kind", "direction", "units",
        "balance", "notes", "confidence", "owner"]

def add(std, game, nid, direction, units):
    if used[game].get(nid) == std["std_id"]:
        return
    if nid in used[game]:
        sys.exit(f"{game} {nid} {games[game].get(nid, {}).get('name')} in both {used[game][nid]} and {std['std_id']}")
    used[game][nid] = std["std_id"]
    g = games[game].get(nid, {"name": "", "kind": ""})
    out.append({**std, "game": game, "native_id": nid[1], "native_name": g["name"], "native_kind": g["kind"],
                "direction": direction, "units": units})

def resolve(game, tok):
    tok = tok.strip()
    if tok.startswith("#"):
        a, _, b = tok[1:].partition("-")
        lo, hi = int(a), int(b or a)
        ids = [k for k in games[game] if lo <= k[1] <= hi]
        if not ids:
            sys.exit(f"{game}: nothing in {tok}")
        return ids
    ids = by_name[game].get(tok.lower())
    if not ids:
        sys.exit(f"{game}: no row named {tok!r}")
    return ids

for line in open(f"{S}/an/groups.txt", encoding="utf-8"):
    line = line.rstrip("\n")
    if not line.strip() or line.startswith("#"):
        continue
    f = [x.strip() for x in line.split("|")]
    f += [""] * (11 - len(f))
    std = dict(std_id=f[0], category=f[1], rule=f[2], std_name=f[3], balance=f[7], notes=f[8], confidence=f[9], owner=f[10])
    for game, col in (("ds1", f[4]), ("ds2", f[5]), ("ds3", f[6])):
        first = True
        for tok in [t for t in col.split(";") if t.strip()]:
            tok = tok.strip()
            if tok.startswith("+new:"):
                out.append({**std, "game": game, "native_id": "", "native_name": tok[5:], "native_kind": "goods",
                            "direction": "new-row", "units": 1})
                continue
            inonly = tok.startswith("*")
            tok = tok.lstrip("*")
            units = 1
            m = re.match(r"(.*) x(\d+)$", tok)
            if m:
                tok, units = m.group(1), int(m.group(2))
            for nid in resolve(game, tok):
                d = "in" if inonly or not first else "both"
                add(std, game, nid, d, units)
                first = False if d == "both" else first
            # a "+N" ring tier or a level row after the first stays readable and writable: mark tiers as both
    # "+N" ring tiers and Estus level rows are the same standard at another level: written by tier, not "in" only
    for r in out:
        if r["std_id"] == std["std_id"] and r["direction"] == "in" and (re.search(r"\+\d+$", r["native_name"]) or r["category"] == "estus"):
            r["direction"] = "tier"

# ---- soul items: one standard per soul value
soul_std = {}
for game, rows in games.items():
    for key, g in sorted(rows.items()):
        i = key[1]
        if key in used[game] or g["kind"] != "goods":
            continue
        boss = (game == "ds1" and 700 <= i < 800) or (game == "ds3" and 700 <= i < 800) or (game == "ds2" and (64000000 <= i < 65000000 or g["name"] == "Soul of Nadalia, Bride of Ash"))
        if g["soul"] and not boss:
            v = g["soul"]
            std = soul_std.setdefault(v, dict(std_id=f"soul.{v}", std_name=f"Soul item worth {v} souls", category="soul", rule="value",
                                               balance="Converted by soul value: a game without a {v}-soul item gets its native items that add up to the value, remainder added to held souls".replace("{v}", str(v)),
                                               notes="Matched by value, not name: DS1 Soul of a Nameless Soldier = 800 but DS3's = 2000; Bonfire's Proud Knight -> Proud Paladin map is 2000 -> 500",
                                               confidence="medium" if game == "ds2" else "high", owner=""))
            dup = any(r["std_id"] == std["std_id"] and r["game"] == game for r in out)
            add(std, game, key, "in" if dup else "both", 1)

# ---- everything left: boss souls, world/key items, native-only items
for game, rows in games.items():
    for key, g in sorted(rows.items()):
        i = key[1]
        if key in used[game]:
            continue
        n = g["name"]
        boss = (game in ("ds1", "ds3") and 700 <= i < 800 and g["kind"] == "goods") or (game == "ds2" and 64000000 <= i < 65000000)
        world = (game in ("ds1", "ds3") and g["kind"] == "goods" and g["type"] == "1") or (game == "ds2" and g["type"] == "9000")
        tiered = re.search(r"\+\d+$", n)
        slug = re.sub(r"[^a-z0-9]+", "-", re.sub(r"\+\d+$", "", n).lower()).strip("-")
        if boss:
            std = dict(std_id=f"boss-soul.{game}.{slug}", std_name=n, category="boss-soul", rule="native",
                       balance="Kept for its own game's boss-weapon trades; the launcher may offer 'consume for souls' at its soul value elsewhere",
                       notes="", confidence="high", owner="")
        elif world:
            std = dict(std_id=f"world.{game}.{slug}", std_name=n, category="key", rule="world", balance="",
                       notes="Key/progress item: stays in this game's save, shown read-only in the launcher", confidence="high", owner="")
        elif g["kind"] == "covenant" or (game == "ds2" and re.search(r"Seal|Crest of", n)) or n in ("Darkmoon Blade Covenant Ring", "Cat Covenant Ring", "Covenant of Artorias"):
            std = dict(std_id=f"covenant.{game}.{slug}", std_name=n, category="covenant", rule="native", balance="",
                       notes="Covenant membership item: see the covenant section of the doc", confidence="medium", owner="multiplayer-thread")
        else:
            std = dict(std_id=f"{g['kind']}.{game}.{slug}", std_name=n, category=g["kind"], rule="native", balance="",
                       notes="No counterpart in the other games: held in the launcher stash while playing them", confidence="high", owner="")
        if tiered:
            std = {**std, "std_name": re.sub(r"\+\d+$", "", n)}
        add(std, game, key, "tier" if tiered else "both", 1)

with open(OUT, "w", encoding="utf-8", newline="") as o:
    o.write("# DSCollection cross-game item standard. One row per (standard item, game, native item). Generated by build.py from\n")
    o.write("# DSR GameParam, DS2 SotFS regulation (Echoes build) and DS3 Data0 (Bonfire build) on 2026-10-30. direction: both = read and\n")
    o.write("# written; in = read only (mod duplicate or variant); tier = written for that +N tier; new-row = needs a new param row.\n")
    w = csv.DictWriter(o, COLS, delimiter="\t", extrasaction="ignore", lineterminator="\n")
    w.writeheader()
    for r in out:
        w.writerow(r)

from collections import Counter
print("rows", len(out), "standards", len({r["std_id"] for r in out}))
print(Counter((r["rule"]) for r in {r["std_id"]: r for r in out}.values()))
print({gm: len(used[gm]) for gm in games}, {gm: len(games[gm]) for gm in games})
