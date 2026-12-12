import json,shutil
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]/'artifacts/wearable-export-20261210'
merged=[]
for f in sorted(ROOT.glob('results-shard*.json')):merged.extend(json.loads(f.read_text(encoding='utf-8-sig')))
for sub in ['supplement','supplement2','supplement3','retry']:
 p=ROOT/sub
 if not (p/'results.json').exists():continue
 results=json.loads((p/'results.json').read_text(encoding='utf-8-sig'))
 for r in results:
  if r['status']=='ok':
   src=p/r['file'];dest=ROOT/r['file'];dest.parent.mkdir(parents=True,exist_ok=True)
   shutil.copytree(src.parent,dest.parent,dirs_exist_ok=True)
 merged.extend(results)
(ROOT/'raw-export-results.json').write_text(json.dumps(merged,ensure_ascii=False,indent=2),encoding='utf-8')
excluded={'weapon_cars_weapon_car_assets','weapon_cars_weapon_car_assets_dog','weapon_cars_weapon_car_assets_horse'}
(ROOT/'excluded-nonwearable-scene-results.json').write_text(json.dumps([r for r in merged if r['name'] in excluded],ensure_ascii=False,indent=2),encoding='utf-8')
merged=[r for r in merged if r['name'] not in excluded]
for r in merged:
 if r['status']=='failed' and 'No converted geometry' in r.get('error',''):r['status']='empty_geometry'
 if r['status']=='failed' and 'Invalid skinning: bones=1320' in r.get('error',''):r['status']='rejected_invalid_source_skin'
# Drop stale empty notices when the same source has a concrete rejection.
merged=[r for r in merged if not (r['status']=='empty' and any(x['name']==r['name'] and x['status']=='rejected_invalid_source_skin' for x in merged))]
seen=set();dedup=[]
for r in merged:
 key=(r['name'],r.get('gameObject'),r['status'])
 if key not in seen:seen.add(key);dedup.append(r)
merged=dedup
# Only directories with a successful result belong to the deliverable tree.
valid={str((ROOT/r['file']).parent.resolve()) for r in merged if r['status']=='ok'}
for source in list((ROOT/'models').iterdir()):
 if source.is_dir():
  for model in list(source.iterdir()):
   if model.is_dir() and str(model.resolve()) not in valid:shutil.rmtree(model)
  if not any(source.iterdir()):source.rmdir()
rows=json.loads((ROOT/'model-map.json').read_text(encoding='utf-8'))
(ROOT/'excluded-nonwearable-scene-sources.json').write_text(json.dumps([r for r in rows if r['name'] in excluded],ensure_ascii=False,indent=2),encoding='utf-8')
(ROOT/'model-map.json').write_text(json.dumps([r for r in rows if r['name'] not in excluded],ensure_ascii=False,indent=2),encoding='utf-8')
audit=json.loads((ROOT/'manifest-audit.json').read_text(encoding='utf-8'));audit['selected']=len([r for r in rows if r['name'] not in excluded]);audit['excluded_nonwearable_scene_packages']=sorted(excluded)
(ROOT/'manifest-audit.json').write_text(json.dumps(audit,ensure_ascii=False,indent=2),encoding='utf-8')
(ROOT/'results.json').write_text(json.dumps(merged,ensure_ascii=False,indent=2),encoding='utf-8')
print('merged',len(merged),'candidate names',len(set(r['name'] for r in merged)))
