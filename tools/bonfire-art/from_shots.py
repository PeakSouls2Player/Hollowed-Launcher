"""Replaces the DS2 and DSR pictures in data/bonfire-art with in-game shots.

python from_shots.py <repo root> <shots dir> [picks.json]

<shots dir>/<game>/<bonfire>-c<N>.jpg are the candidates one boot per bonfire took (photo mode's self-test, HUD hidden;
the harness lives outside the repo). picks.json ({"ds2": {"4650": "c2"}, "dsr": {...}}) names the candidate per bonfire;
a bonfire without a pick takes c1, one without any candidate keeps its current picture. DS2 picks lose the bottom 26.5%
first (the action prompt photo mode cannot hide; above_prompt). Each pick is cropped to 16:9,
scaled to at most 1280 wide and saved as JPEG q86, as build_art.py does. CREDITS.md: the wiki rows of a game whose
bonfires all have shots are dropped and the game's line says where its pictures come from.
"""
import json, os, re, sys
from PIL import Image

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
repo, shots = sys.argv[1], sys.argv[2]
picks = json.load(open(sys.argv[3], encoding='utf-8')) if len(sys.argv) > 3 else {}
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
    if g not in ('ds2', 'dsr'): continue
    pick = picks.get(g, {}).get(bid, 'c1')
    src = os.path.join(shots, g, f'{bid}-{pick}.jpg')
    if not os.path.exists(src):
        missing.setdefault(g, []).append(f'{bid} {name}')
        continue
    im = Image.open(src)
    save(above_prompt(im) if g == 'ds2' else im, os.path.join(out, g, f'{bid}.jpg'))
    done.setdefault(g, []).append(bid)

credits = os.path.join(out, 'CREDITS.md')
text = open(credits, encoding='utf-8').read()
full = [g for g in ('ds2', 'dsr') if done.get(g) and not missing.get(g)]
if full:
    names = {'ds2': 'DS2', 'dsr': 'DSR'}
    lines = text.split('\n')
    lines = [l for l in lines if not any(l.startswith(f'| {names[g]} |') for g in full)]
    text = '\n'.join(lines)
    left = [names[g] for g in ('dsr', 'ds2') if g not in full]
    shot_line = (f"- {' and '.join(names[g] for g in ('dsr', 'ds2') if g in full)}: in-game screenshots taken with the "
                 "Collection's photo mode (HUD hidden) at each bonfire, cropped to 16:9 by `tools/bonfire-art/from_shots.py`.")
    wiki_line = (f"- {' and '.join(left)}: screenshots from the community wikis below, cropped to 16:9 and resized; "
                 "each file keeps its wiki's license.") if left else None
    text = re.sub(r"^- DSR and DS2: .*$", '\n'.join(x for x in (shot_line, wiki_line) if x), text, flags=re.M)
    if not left:
        text = re.sub(r"\n\| Game \| Bonfire \| Source file \| Wiki \| License \|\n\|---\|---\|---\|---\|---\|\n?", '\n', text)
    open(credits, 'w', encoding='utf-8', newline='\n').write(text.rstrip('\n') + '\n')
for g in ('ds2', 'dsr'):
    print(g, len(done.get(g, [])), 'replaced;', 'kept (no shot):', ', '.join(missing.get(g, [])) or 'none')
