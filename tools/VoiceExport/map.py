import sys,json,hashlib,zlib,collections
from pathlib import Path
root=Path(__file__).resolve().parents[2];sys.path.insert(0,str(root/'tools/ModelExport'))
from map_models import parse_manifest
out=root/'artifacts/voice-export-20261211';out.mkdir(parents=True,exist_ok=True)
game=Path('D:/TapTap/PC Games/176228/launcher_Data');m=parse_manifest(game/'yoo/DefaultPackage/ManifestFiles/PackageManifest_DefaultPackage_2026-11-25-19-54-41.bytes')
assets=[a for a in m['assets'] if '/voice/' in a['asset_path'].lower()]
ids=sorted({a['bundle_id'] for a in assets}|{b['id'] for b in m['bundles'] if '_voice_' in b['name'].lower()})
verified={}
def resolve(i):
 if i in verified:return verified[i]['path']
 b=m['bundles'][i];h=b['hash'];found=None
 for p in [game/'StreamingAssets/yoo/DefaultPackage'/f'{h}.bundle',game/'yoo/DefaultPackage/CacheFiles'/h[:2]/h/'__data']:
  if not p.is_file() or p.stat().st_size!=b['size']:continue
  data=p.read_bytes()
  if hashlib.md5(data).hexdigest()==h and zlib.crc32(data)==int.from_bytes(bytes.fromhex(b['crc']),'little'):found=str(p);break
 verified[i]=dict(id=i,bundle=b['name'],hash=h,bytes=b['size'],path=found,status='ok' if found else 'missing');return found
rows=[]
for index,i in enumerate(ids):
 b=m['bundles'][i];pending=list(b['dependency_ids']);seen={i}
 while pending:
  j=pending.pop()
  if j in seen:continue
  seen.add(j);pending+=m['bundles'][j]['dependency_ids']
 aa=[a for a in assets if a['bundle_id']==i]
 rows.append(dict(index=index,bundle=b['name'],path=resolve(i),dependencies=[resolve(j) for j in sorted(seen-{i})],assets=aa))
(out/'disk-map.json').write_text(json.dumps(rows,ensure_ascii=False,indent=2),encoding='utf-8')
(out/'bundle-verification.json').write_text(json.dumps(list(verified.values()),ensure_ascii=False,indent=2),encoding='utf-8')
(out/'voice-assets.json').write_text(json.dumps(assets,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(dict(manifest=m['version'],voice_assets=len(assets),voice_bundles=len(rows),unique_bundles=len(verified),missing=[v for v in verified.values() if not v['path']],groups=collections.Counter('/'.join(a['asset_path'].split('/')[2:5]) for a in assets),examples=[a['asset_path'] for a in assets[:8]]),ensure_ascii=True,indent=2))
