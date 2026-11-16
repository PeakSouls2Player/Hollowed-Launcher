"""Replaces the DS2 and DSR pictures in data/bonfire-art with in-game shots.

python from_shots.py <repo root> <shots dir> [picks.json] [--only-picked <game>[,<game>]] [--games <game>[,<game>]] [--no-prompt]

<shots dir>/<game>/<bonfire>-c<N>.jpg are the candidates one boot per bonfire took (photo mode's self-test, HUD hidden;
the harness lives outside the repo). picks.json ({"ds2": {"4650": "c2"}, "dsr": {...}}) names the candidate per bonfire;
a bonfire without a pick takes c1, one without any candidate keeps its current picture; with --only-picked, a game's
bonfires without a pick keep their current picture too. DS2 picks lose the bottom 26.5%
first (the action prompt photo mode cannot hide; above_prompt), unless --no-prompt: shots taken with [photo] hide_player,
where the character is out of the picture and no prompt shows, keep the whole frame. --games limits the run to those games
(the others' pictures and CREDITS rows stay as they are). Each pick is cropped to 16:9,
scaled to at most 1280 wide and saved as JPEG q86, as build_art.py does. CREDITS.md: each replaced bonfire's row
says "in-game capture (photo mode)"; the wiki rows of the others stay, and the list above the table says which is which.
"""
import json, os, re, sys
from PIL import Image

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
args = [a for a in sys.argv[1:]]
only = set()
if '--only-picked' in args:
    i = args.index('--only-picked')
    only = {g.strip().lower() for g in args[i + 1].split(',')}
    del args[i:i + 2]
games = {'ds2', 'dsr'}
if '--games' in args:
    i = args.index('--games')
    games = {g.strip().lower() for g in args[i + 1].split(',')}
    del args[i:i + 2]
no_prompt = '--no-prompt' in args
if no_prompt: args.remove('--no-prompt')
repo, shots = args[0], args[1]
picks = json.load(open(args[2], encoding='utf-8')) if len(args) > 2 else {}
out = os.path.join(repo, 'data', 'bonfire-art')
rows = [l.rstrip('\n').split('\t') for l in open(os.path.join(repo, 'data', 'difficulty', 'bonfires.tsv'), encoding='utf-8')
        if l[0] != '#' and not l.startswith('game\t')]


def save(im, path, max_w=1280, ratio=16 / 9):  # the same crop and size as build_art.py
    im = im.convert('RGB')
    w, h = im.size
    if abs(w / h - ratio) > 0.02:
        if w / h > ratio: nw = round(h * ratio); im = im.crop(((w - nw) // 2, 0, (w - nw) // 2 + nw, h))
        else: nh = round(w / ratio); top = max(0, int((h - nh) * 0.4)); im = im.crop((0, top, w, top + nh))
    if im.width > max_w: im = im.resize((max_w, round(im.height * max_w / im.width)), Image.LANCZOS)
    im.save(path, 'JPEG', quality=86, optimize=True, progressive=True)


def above_prompt(im, top=0.735):
    """DS2: photo mode does not hide the action prompt ("Rest at bonfire"), a box whose top edge sits at 73.5% of the
    picture's height, centred. Keeps the 16:9 area above it, centred (the self-test poses aim at the middle)."""
    w, h = im.size
    nh = int(h * top)
    nw = round(nh * 16 / 9)
    return im.crop(((w - nw) // 2, 0, (w - nw) // 2 + nw, nh))


done, missing = {}, {}
for game, bid, _, name, area, _ in rows:
    g = game.lower()
    if g not in games: continue
    if g in only and bid not in picks.get(g, {}):
        missing.setdefault(g, []).append(f'{bid} {name} (not picked)')
        continue
    pick = picks.get(g, {}).get(bid, 'c1')
    src = os.path.join(shots, g, f'{bid}-{pick}.jpg')
    if not os.path.exists(src):
        missing.setdefault(g, []).append(f'{bid} {name}')
        continue
    im = Image.open(src)
    save(above_prompt(im) if g == 'ds2' and not no_prompt else im, os.path.join(out, g, f'{bid}.jpg'))
    done.setdefault(g, []).append((bid, name))

credits = os.path.join(out, 'CREDITS.md')
text = open(credits, encoding='utf-8').read()
names = {'ds2': 'DS2', 'dsr': 'DSR'}
SHOT = '| in-game capture (photo mode) | the Collection\'s photo mode | game screenshot, FromSoftware |'
lines = text.split('\n')
for g, items in done.items():
    shot = {n for _, n in items}
    for k, l in enumerate(lines):
        for n in shot:
            if l.startswith(f'| {names[g]} | {n} |'):
                lines[k] = f'| {names[g]} | {n} {SHOT}'
text = '\n'.join(lines)
shot_parts, wiki_parts = [], []
for g in ('ds2', 'dsr'):
    n_done, n_all = len(done.get(g, [])), sum(1 for r in rows if r[0].lower() == g)
    if n_done == n_all: shot_parts.append(names[g])
    elif n_done:
        shot_parts.append(f"{names[g]} {', '.join(n for _, n in done[g])}")
        wiki_parts.append(f'The other {names[g]} bonfires')
    else: wiki_parts.append(names[g])
bullets = []
if shot_parts:
    bullets.append(f"- {' and '.join(shot_parts)}: in-game captures with the Collection's photo mode (HUD hidden) at each "
                   "bonfire, cropped to 16:9 by `tools/bonfire-art/from_shots.py`; marked \"in-game capture (photo mode)\" below.")
if wiki_parts:
    bullets.append(f"- {' and '.join(wiki_parts)}: screenshots from the community wikis below, cropped to 16:9 and resized; "
                   "each file keeps its wiki's license.")
if games != {'ds2', 'dsr'}: bullets = []  # a run over some games only leaves the summary above the table as it is
if bullets: text = re.sub(r"^- (DSR and DS2|DS2 and DSR|DSR|DS2|[Tt]he other)[^\n]*(\n- (?!DS3)[^\n]*)*$", '\n'.join(bullets), text, count=1,
              flags=re.M)
open(credits, 'w', encoding='utf-8', newline='\n').write(text.rstrip('\n') + '\n')
for g in ('ds2', 'dsr'):
    print(g, len(done.get(g, [])), 'replaced;', 'kept:', len(missing.get(g, [])))
