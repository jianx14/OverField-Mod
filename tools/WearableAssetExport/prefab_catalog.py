import sys,json,re
from pathlib import Path
sys.dont_write_bytecode=True
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'ModelExport'))
from map_models import parse_manifest
ROOT=Path(__file__).resolve().parents[2]/'artifacts/wearable-export-20261210'
m=parse_manifest(Path('D:/TapTap/PC Games/176228/launcher_Data/yoo/DefaultPackage/ManifestFiles/PackageManifest_DefaultPackage_2026-11-25-19-54-41.bytes'))
rows=json.loads((ROOT/'model-map.json').read_text(encoding='utf-8'));sources={r['bundle']:r['name'] for r in rows};bundles=m['bundles'];catalog=[]
for a in m['assets']:
 if not a['asset_path'].lower().startswith('assets/resbundle/model/fashion/') or not a['asset_path'].endswith('.prefab'):continue
 seen={a['bundle_id']};pending=list(bundles[a['bundle_id']]['dependency_ids'])
 while pending:
  j=pending.pop()
  if j in seen:continue
  seen.add(j);pending.extend(bundles[j]['dependency_ids'])
 geometry=[]; used=set()
 for j in sorted(seen):
  original=bundles[j]['name'];highest=re.sub(r'_lod\d+(?=\.bundle$)','',original)
  if highest in sources and highest not in used:
   used.add(highest);geometry.append(dict(source=sources[highest],bundle=highest,referenced_bundle=original,highest_detail_substitution=highest!=original))
 if not geometry and '_mobile' in bundles[a['bundle_id']]['name']:
  desktop=bundles[a['bundle_id']]['name'].replace('_mobile.bundle','.bundle')
  if desktop in sources:geometry=[dict(source=sources[desktop],bundle=desktop,referenced_bundle=bundles[a['bundle_id']]['name'],highest_detail_substitution=True)]
 path=a['asset_path'];kind=next((x for x in ['hair','hat','pend','body','face'] if x in path.lower()),'other')
 catalog.append(dict(asset_path=path,address=a['address'],bundle=bundles[a['bundle_id']]['name'],part=kind,mobile='_mobile' in path.lower(),source_geometry=geometry,lod_note='mobile prefab may reference low LOD; corresponding highest-detail source listed where shared'))
(ROOT/'prefab-catalog.json').write_text(json.dumps(catalog,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(dict(prefab_assets=len(catalog),parts={k:sum(r['part']==k for r in catalog) for k in ['hair','hat','pend','body','face','other']},without_direct_highest_source=sum(not r['source_geometry'] for r in catalog))))
