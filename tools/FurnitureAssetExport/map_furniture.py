import sys,json,hashlib,zlib
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'ModelExport'))
from map_models import parse_manifest
ROOT=Path(__file__).resolve().parents[2]/'artifacts/furniture-export-20261210'
GAME=Path('D:/TapTap/PC Games/176228/launcher_Data')
ROOT.mkdir(parents=True,exist_ok=True)
md=GAME/'yoo/DefaultPackage/ManifestFiles'
m=parse_manifest(md/'PackageManifest_DefaultPackage_2026-11-25-19-54-41.bytes')
x=parse_manifest(md/'PackageManifest_DefaultPackage_5018-08-04-01-01-06.bytes')
b=m['bundles']; xb={v['name']:v for v in x['bundles']}
changes=[{'name':v['name'],'official':v,'future':xb.get(v['name'])} for v in b if xb.get(v['name'])!=v]
comparison={'selected':m['version'],'future_version':x['version'],'official_assets':len(m['assets']),'future_assets':len(x['assets']),'official_bundles':len(b),'future_bundles':len(x['bundles']),'changed_bundles':changes,'added_future_bundles':[v for v in x['bundles'] if v['name'] not in {q['name'] for q in b}],'asset_records_equal':m['assets']==x['assets']}
(ROOT/'manifest-comparison.json').write_text(json.dumps(comparison,ensure_ascii=False,indent=2),encoding='utf-8')
(ROOT/'official-manifest.json').write_text(json.dumps(m,ensure_ascii=False,indent=2),encoding='utf-8')
assets={}
for a in m['assets']:assets.setdefault(a['bundle_id'],[]).append(a['asset_path'])
ids={v['id'] for v in b if 'furniture' in v['name'].lower()}|{a['bundle_id'] for a in m['assets'] if 'furniture' in a['asset_path'].lower()}
seen=set(ids);pending=list(ids)
while pending:
 for d in b[pending.pop()]['dependency_ids']:
  if d not in seen:seen.add(d);pending.append(d)
verified={}
for i in sorted(seen):
 v=b[i];h=v['hash'];checks=[];found=None
 for p in [GAME/f'StreamingAssets/yoo/DefaultPackage/{h}.bundle',GAME/f'yoo/DefaultPackage/CacheFiles/{h[:2]}/{h}/__data']:
  if not p.is_file():continue
  data=p.read_bytes();actual=hashlib.md5(data).hexdigest();crc=zlib.crc32(data);ok=len(data)==v['size'] and actual==h and crc==int.from_bytes(bytes.fromhex(v['crc']),'little')
  checks.append({'path':str(p),'size':len(data),'md5':actual,'crc32':crc,'valid':ok})
  if ok:found=str(p);break
 verified[i]={'id':i,'bundle':v['name'],'path':found,'checks':checks}
(ROOT/'bundle-verification.json').write_text(json.dumps(list(verified.values()),ensure_ascii=False,indent=2),encoding='utf-8')
rows=[]
for i in sorted(ids):
 deps=set();pending=list(b[i]['dependency_ids'])
 while pending:
  d=pending.pop()
  if d in deps or d==i:continue
  deps.add(d);pending.extend(b[d]['dependency_ids'])
 rows.append({'name':b[i]['name'].removesuffix('.bundle'),'bundle_id':i,'bundle':b[i]['name'],'path':verified[i]['path'],'dependencies':[verified[d]['path'] for d in sorted(deps) if verified[d]['path']],'dependency_ids':sorted(deps),'missing_dependencies':[b[d]['name'] for d in deps if not verified[d]['path']],'assets':assets.get(i,[])})
(ROOT/'model-map.json').write_text(json.dumps(rows,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps({'candidates':len(rows),'dependency_bundles':len(seen),'missing':sum(not v['path'] for v in verified.values()),'changed_bundles':len(changes),'asset_records_equal':comparison['asset_records_equal'],'names':[r['name'] for r in rows]},ensure_ascii=False))
