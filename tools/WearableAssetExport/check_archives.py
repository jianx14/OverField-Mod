import json,hashlib,zipfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]/'artifacts/wearable-export-20261210'
archives=json.loads((ROOT/'archives.json').read_text(encoding='utf-8'));results=json.loads((ROOT/'results.json').read_text(encoding='utf-8'));ok=[r for r in results if r['status']=='ok'];expected={r['file'] for r in ok};seen={};report=[]
for a in archives:
 p=ROOT.parent/a['file'];assert p.stat().st_size<1024**3
 assert hashlib.sha256(p.read_bytes()).hexdigest()==a['sha256']
 with zipfile.ZipFile(p) as z:
  names=set(z.namelist());fbx={n for n in names if n.endswith('.fbx')}
  readme=z.read('README.md').decode('utf-8');assert '三个weapon_cars' in readme
  assert not any('/weapon_cars_' in n for n in names)
  for name in fbx:
   assert name not in seen;seen[name]=a['file'];parent=(ROOT/name).parent
   wanted={f.relative_to(ROOT).as_posix() for f in parent.rglob('*') if f.is_file()};assert wanted<=names,(name,wanted-names)
  report.append(dict(file=a['file'],bytes=p.stat().st_size,models=len(fbx),complete_model_directories=True,no_scene_car_directories=True,sha256_verified=True,readme_current=True))
assert set(seen)==expected
(ROOT/'archive-validation.json').write_text(json.dumps(dict(models=len(seen),all_ok_models_covered=True,parts=report),ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(report,ensure_ascii=False,indent=2))
