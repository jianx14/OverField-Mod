import sys,json,hashlib,zlib,re,collections
sys.dont_write_bytecode=True
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'ModelExport'))
from map_models import parse_manifest
ROOT=Path(__file__).resolve().parents[2]/'artifacts/wearable-export-20261210';ROOT.mkdir(parents=True,exist_ok=True)
GAME=Path('D:/TapTap/PC Games/176228/launcher_Data'); MD=GAME/'yoo/DefaultPackage/ManifestFiles'
latest=parse_manifest(MD/'PackageManifest_DefaultPackage_2026-11-25-19-54-41.bytes'); old=parse_manifest(MD/'PackageManifest_DefaultPackage_2026-11-07-22-39-35.bytes')
checks=json.loads((ROOT/'bundle-verification.json').read_text(encoding='utf-8')) if (ROOT/'bundle-verification.json').exists() else []
cache={c['hash']:c['path'] for c in checks}
def resolve(b):
 h=b['hash']
 if h in cache:return cache[h]
 for p in [GAME/'StreamingAssets/yoo/DefaultPackage'/f'{h}.bundle',GAME/'yoo/DefaultPackage/CacheFiles'/h[:2]/h/'__data']:
  if not p.is_file() or p.stat().st_size!=b['size']:continue
  md=hashlib.md5();crc=0
  with p.open('rb') as f:
   for block in iter(lambda:f.read(1024*1024),b''):md.update(block);crc=zlib.crc32(block,crc)
  if md.hexdigest()==h and crc==int.from_bytes(bytes.fromhex(b['crc']),'little'):
   cache[h]=p.as_posix();checks.append(dict(bundle=b['name'],hash=h,path=p.as_posix(),size=b['size'],verified='size+MD5+CRC32'));return cache[h]
 cache[h]=None;return None
def closure(m,i):
 seen=set();pending=list(m['bundles'][i]['dependency_ids'])
 while pending:
  j=pending.pop()
  if j in seen or j==i:continue
  seen.add(j);pending.extend(m['bundles'][j]['dependency_ids'])
 return sorted(seen)
prefabdeps=set();pending=[j for b in latest['bundles'] if b['name'].startswith('assets_resbundle_model_fashion_') for j in b['dependency_ids']]
while pending:
 j=pending.pop()
 if j in prefabdeps:continue
 prefabdeps.add(j);pending.extend(latest['bundles'][j]['dependency_ids'])
extra_sources={latest['bundles'][j]['name'] for j in prefabdeps if ('assets_development_arts_model_' in latest['bundles'][j]['name']) and latest['bundles'][j]['name'].endswith('_skin.bundle')}
extra_sources.update(['assets_resbundle_model_fashion_fashion_107.bundle','assets_resbundle_model_fashion_fashion_108.bundle','assets_resbundle_model_fashion_fashion_108_face.bundle'])
def selected(n):
 return bool(n in extra_sources or re.match(r'assets_development_arts_model_character_(fashion|hat|pend|character)_.*skin(?:\.bundle)$',n) or n in ['assets_development_arts_model_character_fashion_05.bundle','assets_development_arts_model_character_character.bundle'] or re.match(r'assets_resbundle_model_(weapon|umbrella)_',n))
oldby={b['name']:b for b in old['bundles']};rows=[]
for b in latest['bundles']:
 if not selected(b['name']):continue
 m=latest;source='2026-11-25-19-54-41'; primary=resolve(b);original=b
 if not primary and b['name'] in oldby and resolve(oldby[b['name']]):
  b=oldby[b['name']];m=old;primary=resolve(b);source='2026-11-07-22-39-35 fallback complete source manifest'
 deps=[dict(bundle=m['bundles'][j]['name'],path=resolve(m['bundles'][j]),hash=m['bundles'][j]['hash']) for j in closure(m,b['id'])]
 rows.append(dict(name=b['name'].replace('assets_development_arts_model_character_','').replace('assets_resbundle_model_','').removesuffix('.bundle'),bundle=b['name'],manifest=source,latest_hash=original['hash'],actual_hash=b['hash'],path=primary,dependencies=[d['path'] for d in deps if d['path']],dependency_records=deps,missing_dependencies=[d['bundle'] for d in deps if not d['path']],assets=[a['asset_path'] for a in m['assets'] if a['bundle_id']==b['id']]))
rows.sort(key=lambda r:(not r['name'].startswith('fashion'),r['name']))
(ROOT/'model-map.json').write_text(json.dumps(rows,ensure_ascii=False,indent=2),encoding='utf-8');(ROOT/'bundle-verification.json').write_text(json.dumps(checks,ensure_ascii=False,indent=2),encoding='utf-8')
(ROOT/'manifest-audit.json').write_text(json.dumps(dict(latest=latest['version'],assets=len(latest['assets']),bundles=len(latest['bundles']),selected=len(rows),available=sum(bool(r['path']) for r in rows),missing=[r['name'] for r in rows if not r['path']],fallback=[r['name'] for r in rows if 'fallback' in r['manifest']],lod_policy='highest detail skin; lower LOD bundles excluded; original roots kept',excluded_lod=[b['name'] for b in latest['bundles'] if re.match(r'assets_development_arts_model_character_(fashion|hat|pend|character)_.*_lod\d+\.bundle$',b['name'])]),ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(dict(candidates=len(rows),available=sum(bool(r['path']) for r in rows),incomplete=sum(bool(r['missing_dependencies']) for r in rows),verified=len(checks))))
