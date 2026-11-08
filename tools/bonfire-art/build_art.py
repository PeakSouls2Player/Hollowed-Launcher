"""Builds data/bonfire-art/<game>/<bonfire>.jpg (one picture per bonfire of data/difficulty/bonfires.tsv) and CREDITS.md."""
import json, os, sys
from PIL import Image
here = os.path.dirname(os.path.abspath(__file__))
repo = sys.argv[1]
out = os.path.join(repo, 'data', 'bonfire-art')
picks = json.load(open(os.path.join(here, 'picks.json')))
ds3map = json.load(open(os.path.join(here, 'ds3map.json')))
files = {}
for mf in ('manifest1.json', 'manifest2.json'):
    for e in json.load(open(os.path.join(here, 'dl', mf), encoding='utf-8-sig')):
        if e.get('ok'):
            files.setdefault(e['title'][5:].lower(), e)
wikis = {'fandom': ('Dark Souls Wiki (Fandom)', 'https://darksouls.fandom.com/wiki/File:', 'CC BY-SA 3.0'),
         'ds2wikigg': ('Dark Souls II Wiki (wiki.gg)', 'https://darksouls2.wiki.gg/wiki/File:', 'CC BY-SA 4.0')}
rows = [l.rstrip('\n').split('\t') for l in open(os.path.join(repo, 'data', 'difficulty', 'bonfires.tsv'), encoding='utf-8') if l[0] != '#' and not l.startswith('game\t')]
credits = []
def save(im, path, max_w=1280, ratio=16 / 9):
    im = im.convert('RGB')
    w, h = im.size
    if ratio and abs(w / h - ratio) > 0.02:
        if w / h > ratio: nw = round(h * ratio); im = im.crop(((w - nw) // 2, 0, (w - nw) // 2 + nw, h))
        else: nh = round(w / ratio); top = max(0, int((h - nh) * 0.4)); im = im.crop((0, top, w, top + nh))
    if im.width > max_w: im = im.resize((max_w, round(im.height * max_w / im.width)), Image.LANCZOS)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    im.save(path, 'JPEG', quality=86, optimize=True, progressive=True)
area_count = {}
for game, bid, _, name, area, _ in rows:
    g = game.lower()
    dst = os.path.join(out, g, f'{bid}.jpg')
    if g == 'ds3':
        img = ds3map[bid]
        save(Image.open(os.path.join(here, 'ds3src', f'MENU_MapImage_{img}.png')), dst, ratio=None)
        continue
    if g == 'dsr': title = picks['dsr'][bid]
    else:
        lst = picks['ds2areas'][area]; k = area_count.get(area, 0); area_count[area] = k + 1
        title = lst[k % len(lst)]
    e = files[title.lower()]
    save(Image.open(os.path.join(here, 'dl', e['file'])), dst)
    wn, url, lic = wikis[e['wiki']]
    credits.append(f"| {game} | {name} | [{title}]({url}{title.replace(' ', '_')}) | {wn} | {lic} |")
with open(os.path.join(out, 'CREDITS.md'), 'w', encoding='utf-8', newline='\n') as f:
    f.write("# Bonfire pictures\n\nOne picture per bonfire of `data/difficulty/bonfires.tsv`, named `<game>/<bonfire>.jpg`, shown on the World page and the loading screen. "
            "Built by `tools/bonfire-art/build_art.py`.\n\n"
            "- DS3: the game's own bonfire-travel pictures (`menu/mapimage`, `MENU_MapImage_<id>` named by BonfireWarpParam), FromSoftware.\n"
            "- DSR and DS2: screenshots from the community wikis below, cropped to 16:9 and resized; each file keeps its wiki's license.\n\n"
            "| Game | Bonfire | Source file | Wiki | License |\n|---|---|---|---|---|\n" + '\n'.join(credits) + '\n')
print('ok', sum(len(fs) for _, _, fs in os.walk(out)))
