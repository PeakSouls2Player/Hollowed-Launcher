import struct
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes
KEY=bytes.fromhex("40178130DF0A94543309E171ECBF254C"); P=(1<<127)-1
def ecb(b): e=Cipher(algorithms.AES(KEY),modes.ECB()).encryptor(); return e.update(b)+e.finalize()
def crypt(iv,data):
    ctr=bytes([0x80])+iv[:11]+b'\0\0\0\1'
    d=Cipher(algorithms.AES(KEY),modes.CTR(ctr)).encryptor(); return d.update(data)+d.finalize()
def tag(iv,cipher):
    blk=bytearray(ecb(bytes([0xC0])+bytes(15))); blk[0]&=0x7F; z=int.from_bytes(blk,'big'); acc=0
    for data in (iv[:16],cipher):
        for o in range(0,len(data),12):
            y=data[o:o+12].ljust(12,b'\0'); a,b,c=struct.unpack('<III',y)
            acc=(acc+((a<<64)|(b<<32)|c))*z%P
    acc=(acc+(16<<64)+len(cipher))%P
    r=bytearray(ecb(acc.to_bytes(16,'big'))); c0=ecb(bytes([0x80])+iv[:11]+bytes(4))
    return bytes(x^y for x,y in zip(r,c0))
def decrypt(f): return crypt(f[:16],f[32:])
def encrypt(plain,header): iv=header[:16]; c=crypt(iv,plain); return iv+tag(iv,c)+c
