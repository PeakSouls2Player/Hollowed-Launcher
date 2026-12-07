import struct
def read(b):
    assert b[2]==1 and b[1]==0
    gc,sc,so=struct.unpack_from('<iii',b,0xc); D={}
    for g in range(gc):
        oi,f,l=struct.unpack_from('<iii',b,0x1c+g*12)
        for k in range(l-f+1):
            o=struct.unpack_from('<i',b,so+4*(oi+k))[0]
            if o==0: D[f+k]=None
            else:
                e=o
                while b[e:e+2]!=b'\0\0': e+=2
                D[f+k]=b[o:e].decode('utf-16le')
    return D,b[:0x1c]
def write(D,hdr):
    ids=sorted(D); groups=[]
    for i in ids:
        if groups and groups[-1][2]==i-1: groups[-1][2]=i
        else: groups.append([0,i,i])
    n=0
    for g in groups: g[0]=n; n+=g[2]-g[1]+1
    so=0x1c+12*len(groups); strbase=so+4*n
    strs=bytearray(); offs=[]
    for g in groups:
        for i in range(g[1],g[2]+1):
            s=D.get(i)
            if s is None: offs.append(0)
            else: offs.append(strbase+len(strs)); strs+=s.encode('utf-16le')+b'\0\0'
    out=bytearray(hdr); struct.pack_into('<iiii',out,0xc,len(groups),n,so,0)
    for g in groups: out+=struct.pack('<iii',*g)
    for o in offs: out+=struct.pack('<i',o)
    out+=strs; struct.pack_into('<i',out,4,len(out)); return bytes(out)
