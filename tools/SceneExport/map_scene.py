"""Resolve a scene and all transitive bundle dependencies; validate bytes without changing game files."""
import argparse, importlib.util, json, hashlib, zlib
from pathlib import Path
spec=importlib.util.spec_from_file_location('mapper',Path(__file__).resolve().parents[1]/'ModelExport/map_models.py')
mapper=importlib.util.module_from_spec(spec);spec.loader.exec_module(mapper)
p=argparse.ArgumentParser();p.add_argument('--scene',default='Home_Day_001_Modify');p.add_argument('--output',type=Path,default=Path('artifacts/scene-export-20261123'));a=p.parse_args()
game=mapper.DEFAULT_GAME
manifest=max((game/'yoo/DefaultPackage/ManifestFiles').glob('*.bytes'),key=lambda x:x.name)
m=mapper.parse_manifest(manifest);bundles=m['bundles']
scenes=[s for s in m['assets'] if s['asset_path'].endswith('.unity')]
chosen=next(s for s in scenes if a.scene.lower() in s['asset_path'].lower())
seen=set();pending=[chosen['bundle_id']]
while pending:
 i=pending.pop()
 if i in seen:continue
 seen.add(i);pending.extend(bundles[i]['dependency_ids'])
rows=[]
for i in sorted(seen):
 b=bundles[i];h=b['hash'];paths=[game/'StreamingAssets/yoo/DefaultPackage'/f'{h}.bundle',game/'yoo/DefaultPackage/CacheFiles'/h[:2]/h/'__data']
 path=next((p for p in paths if p.is_file() and p.stat().st_size==b['size']),None)
 valid=False
 if path:
  md5=hashlib.md5();crc=0
  with path.open('rb') as f:
   for block in iter(lambda:f.read(1024*1024),b''):md5.update(block);crc=zlib.crc32(block,crc)
  valid=md5.hexdigest()==h and crc==int.from_bytes(bytes.fromhex(b['crc']),'little')
 rows.append(dict(id=i,name=b['name'],path=str(path) if path else None,md5=h,bytes=b['size'],verified=valid))
r=dict(scene=chosen,manifest=str(manifest),bundles=rows,complete=all(x['verified'] for x in rows),totalBytes=sum(x['bytes'] for x in rows))
a.output.mkdir(parents=True,exist_ok=True);(a.output/'scene-map.json').write_text(json.dumps(r,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(dict(scene=chosen['asset_path'],bundles=len(rows),complete=r['complete'],totalBytes=r['totalBytes'],missing=[x['name'] for x in rows if not x['verified']]),ensure_ascii=False))
