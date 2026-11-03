import base64, sys, glob
def der_int(b, i):
    assert b[i] == 2; i += 1; l = b[i]; i += 1
    if l & 0x80: n = l & 0x7f; l = int.from_bytes(b[i:i+n], 'big'); i += n
    return int.from_bytes(b[i:i+l], 'big'), i + l
def key(pem):
    b = base64.b64decode(''.join(l for l in open(pem).read().splitlines() if not l.startswith('-----')))
    i = 1; l = b[i]; i += 1
    if l & 0x80: i += l & 0x7f
    n, i = der_int(b, i); e, i = der_int(b, i); return n, e
def dec(raw, n, e):
    size = (n.bit_length() + 7) // 8; out = bytearray()
    if len(raw) % size: return None
    for o in range(0, len(raw), size):
        m = pow(int.from_bytes(raw[o:o+size], 'big'), e, n)
        out += m.to_bytes(size - 1, 'big') if m < 1 << (8*(size-1)) else b'\xff'*0
    return bytes(out)
for bhd in sys.argv[1:]:
    raw = open(bhd, 'rb').read()
    for pem in sorted(glob.glob('dlc/*.pem')):
        n, e = key(pem); d = dec(raw, n, e)
        if d and d[:4] == b'BHD5':
            open(bhd + '.dec', 'wb').write(d); print(bhd, pem); break
