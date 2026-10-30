"""Parses the merchants' Wares sections of the local wiki packs into (item, price, stock, requirement, section) rows."""
import json, re, sys

def load(src):
    pages = {}
    for l in open(src, encoding='utf-8-sig'):
        p = json.loads(l)
        pages[p['Title']] = p['Wikitext']
    return pages

def norm(name):
    name = re.sub(r'\s*\((Dark Souls( III| II)?|DS3|DS2|item|Item)\)\s*$', '', name.strip())
    name = name.replace('’', "'").replace('’', "'")
    return re.sub(r'[^a-z0-9]+', ' ', name.lower()).strip()

def plain(text):
    text = re.sub(r'\[\[(?:[^|\]]*\|)?([^\]]*)\]\]', r'\1', text)
    text = re.sub(r"'''?|<[^>]+>|\{\{!\}\}", '', text)
    return re.sub(r'\s+', ' ', text).strip()

def section(w):
    m = re.search(r'^(=+)\s*(Wares|Shop|Inventory|Items for sale|Merchandise)\s*\1\s*$', w, re.M | re.I)
    if not m:
        return ''
    lvl = len(m.group(1))
    rest = w[m.end():]
    n = re.search(r'^={1,%d}[^=].*?={1,%d}\s*$' % (lvl, lvl), rest, re.M)
    return rest[:n.start()] if n else rest

def rows(w):
    """Every item the page's Wares lists: {norm name: [(heading, price, stock, requirement)]}."""
    out = {}
    sec = section(w)
    if not sec:
        return out
    heading = ''
    # {{Wares | type = ... | Name | picture | price | numN = 3 | astN = True}}
    for m in re.finditer(r'^(=+)\s*(.*?)\s*\1\s*$|\{\{Wares\b(.*?)\}\}(?!\})|\{\|(.*?)\n\|\}', sec, re.M | re.S):
        if m.group(1):
            heading = plain(m.group(2))
            continue
        if m.group(3) is not None:
            for line in m.group(3).split('\n'):
                cells = [c.strip() for c in line.split('|')]
                cells = [c for c in cells if c]
                if not cells or '=' in cells[0] and not '{{!}}' in cells[0]:
                    continue
                name = cells[0].split('{{!}}')[-1]
                price = next((c for c in cells[1:] if re.fullmatch(r'[\d,]+', c)), '')
                out.setdefault(norm(name), []).append((heading, price, '', ''))
            continue
        table = m.group(4)
        rowspan_req = None
        for chunk in re.split(r'\n\|-', table)[1:]:
            cells = [c.strip() for c in re.split(r'\n[|!]|\|\|', '\n' + chunk.strip()) if c.strip()]
            links = re.findall(r'\[\[(?!File:)([^|\]]+)(?:\|[^\]]*)?\]\]', chunk)
            if not links:
                continue
            req = ''
            item = None
            price = stock = ''
            for c in cells:
                pc = plain(re.sub(r'^\s*(rowspan|style|valign)[^|]*\|', '', c))
                if re.search(r'rowspan', c) and re.search(r'(?i)defeat|after|give|obtain|offer|kill|purchase|requires|once', pc):
                    rowspan_req = pc
                    req = pc
                elif item is None and '[[' in c and not re.search(r'(?i)^(defeat|after|give|obtain|offer|kill)', pc):
                    item = re.findall(r'\[\[(?!File:)([^|\]]+)(?:\|[^\]]*)?\]\]', c)
                    item = item[-1] if item else None
                elif re.fullmatch(r'[\d,]+|∞|-', pc):
                    if price == '' and stock == '' and pc in ('∞',) or (re.fullmatch(r'\d', pc) and price == ''):
                        stock = pc
                    else:
                        price = pc
                elif re.search(r'(?i)defeat|after|give|obtain|offer|kill|purchase|requires|once|available|ng\+|journey', pc):
                    req = pc
            if item is None:
                continue
            if not req and rowspan_req and 'rowspan' not in chunk:
                req = rowspan_req
            out.setdefault(norm(item), []).append((heading, price, stock, req))
    return out

if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    pages = load(sys.argv[1])
    for k, v in rows(pages[sys.argv[2]]).items():
        print(k, v)
