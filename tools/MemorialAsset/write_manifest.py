from pathlib import Path
from PIL import Image
import json,hashlib,struct
out=Path(__file__).resolve().parents[2]/'artifacts/memorial'
for name in ['preview.png','preview-front.png']:
    p=out/name
    im=Image.open(p); im.load(); im.save(p,format='PNG')
def readz(f):
    b=bytearray()
    while True:
        c=f.read(1)
        if c==b'\0':return b.decode()
        if not c:raise ValueError('EOF')
        b.extend(c)
with (out/'memorial.bundle').open('rb') as f:
    signature=readz(f);version=struct.unpack('>I',f.read(4))[0];uv=readz(f);rev=readz(f)
    size,compressed,uncompressed,flags=struct.unpack('>QIII',f.read(20))
assert signature=='UnityFS'
assert flags&63 in (2,3),f'Expected LZ4 block-info compression, flags={flags}'
files=[]
for name in ['memorial.blend','memorial.fbx','memorial.bundle','MemorialFace.png','user-image.png','preview.png','preview-front.png','geometry.json','unity-verification.json','unity-preview.png','unity-render-evidence.json']:
    p=out/name
    if p.exists():
        b=p.read_bytes();files.append({'file':name,'bytes':len(b),'md5':hashlib.md5(b).hexdigest(),'sha256':hashlib.sha256(b).hexdigest()})
verification=json.loads((out/'unity-verification.json').read_text(encoding='utf-8-sig'))
assert verification['verdict']=='pass'
manifest={'verdict':'pass','units':'meters','unityAxes':{'width':'X','up':'Y','front':'+Z','bottomY':0},'dimensions':{'base':[1.95,.18,.65],'bodyBottomWidth':1.65,'bodyTopWidth':1.48,'bodyHeight':1.15,'bodyBackwardLean':.08,'overall':[1.95,1.33,.65]},'bundle':{'target':'StandaloneWindows64','unity':'2021.3.45f2c1','compression':'LZ4','unityFSFlags':flags,'prefab':'assets/memorial/memorial.prefab','colliders':0},'texture':json.loads((out/'texture-evidence.json').read_text()),'files':files,'notes':['Source image is entirely preserved; no duplicate date text.','Unity mesh assets use the same evaluated geometry exported from Blender, converted (x,y,z)->(x,z,-y).','Unlit shader strips unused normals; verification derives orientation from triangle winding.','Plugin audit_help unavailable (ECONNREFUSED 127.0.0.1:9876); direct Blender executable and actual Unity reload used as requested.']}
(out/'manifest.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(manifest['bundle']));print('MANIFEST_PASS')
