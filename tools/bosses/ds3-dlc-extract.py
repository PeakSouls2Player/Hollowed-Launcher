"""Pulls a few files out of DS3's DLC archives (DLC1/DLC2 .bhd/.bdt), read only.

usage: ds3_dlc_extract.py GAME_DIR KEY_DIR OUT_DIR /chr/c6020 [/chr/c6211 ...]
Each argument is a path prefix (DS3's own lower-case paths). The .bhd header is RSA-encrypted with one of UXM's
public keys (tried in turn); files may be AES-128-ECB encrypted over listed ranges. Layout as in SoulsFormats BHD5
(DarkSouls3): bucket table, then per file u32 hash, i32 padded size, i64 offset, i64 sha offset, i64 aes offset,
i64 unpadded size. Paths hash as h = h*37 + c over the lower-case path, 32-bit.
"""
import os, struct, sys, glob
from cryptography.hazmat.primitives.serialization import load_pem_public_key
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes


def rsa_raw(data, pem):
    try:
        key = load_pem_public_key(open(pem, 'rb').read()).public_numbers()
    except Exception:
        return None
    n, e = key.n, key.e
    k = (n.bit_length() + 7) // 8
    if len(data) % k:
        return None
    out = bytearray()
    for i in range(0, len(data), k):
        m = pow(int.from_bytes(data[i:i + k], 'big'), e, n)
        block = m.to_bytes(k - 1, 'big') if m < (1 << (8 * (k - 1))) else None
        if block is None:
            return None
        out += block
        if i == 0 and not out.startswith(b'BHD5'):
            return None
    return bytes(out)


def path_hash(p):
    h = 0
    for c in p.lower().replace('\\', '/'):
        h = (h * 37 + ord(c)) & 0xFFFFFFFF
    return h


def entries(bhd):
    assert bhd[:4] == b'BHD5'
    count, offset = struct.unpack_from('<ii', bhd, 0x10)
    for b in range(count):
        n, at = struct.unpack_from('<ii', bhd, offset + 8 * b)
        for f in range(n):
            h, size, off, sha, aes, unpadded = struct.unpack_from('<Iiqqqq', bhd, at + 40 * f)
            yield h, size, off, aes, unpadded


def main():
    game, keys, out = sys.argv[1:4]
    prefixes = sys.argv[4:]
    # Candidate names: every DS3 chr file kind for each prefix.
    kinds = ['.chrbnd.dcx', '.texbnd.dcx', '.anibnd.dcx', '.behbnd.dcx']
    wanted = {}
    for p in prefixes:
        for k in kinds:
            wanted[path_hash(p + k)] = p + k
    for arc in ['DLC1', 'DLC2']:
        raw = open(os.path.join(game, arc + '.bhd'), 'rb').read()
        bhd = None
        for pem in sorted(glob.glob(os.path.join(keys, '*.pem'))):
            bhd = rsa_raw(raw, pem)
            if bhd:
                break
        if not bhd:
            print(arc, 'no key decrypts it'); continue
        with open(os.path.join(game, arc + '.bdt'), 'rb') as bdt:
            for h, size, off, aes, unpadded in entries(bhd):
                name = wanted.get(h)
                if not name or name.endswith(('.anibnd.dcx', '.behbnd.dcx')):
                    continue
                bdt.seek(off)
                data = bytearray(bdt.read(size))
                if aes > 0:
                    key = bhd[aes:aes + 16]
                    nr, = struct.unpack_from('<i', bhd, aes + 16)
                    dec = Cipher(algorithms.AES(key), modes.ECB()).decryptor()
                    for r in range(nr):
                        s, e = struct.unpack_from('<qq', bhd, aes + 20 + 16 * r)
                        if s >= 0 and e > s:
                            data[s:e] = dec.update(bytes(data[s:e]))
                if unpadded > 0:
                    data = data[:unpadded]
                target = os.path.join(out, name.lstrip('/'))
                os.makedirs(os.path.dirname(target), exist_ok=True)
                open(target, 'wb').write(data)
                print(arc, name, len(data), data[:4])


main()
