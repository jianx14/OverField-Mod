from pathlib import Path
import json
r=Path(__file__).resolve().parents[2]/'artifacts/furniture-export-20261210'
output=[]
for p in sorted((r/'workers').glob('part*')):
 rows=json.loads((p/'results.json').read_text(encoding='utf-8-sig')) if (p/'results.json').exists() else []
 output.append({'worker':p.name,'completed_bundles':len({x['name'] for x in rows}),'ok':sum(x['status']=='ok' for x in rows),'failed':sum(x['status']=='failed' for x in rows)})
print(json.dumps({'fbx_files':len(list((r/'models').rglob('*.fbx'))),'workers':output},indent=2))
