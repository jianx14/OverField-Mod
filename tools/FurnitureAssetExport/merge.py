import json
from pathlib import Path
r=Path(__file__).resolve().parents[2]/'artifacts/furniture-export-20261210'
rows=json.loads((r/'results.json').read_text(encoding='utf-8-sig'))
for p in sorted((r/'workers').glob('part*/results.json')):rows.extend(json.loads(p.read_text(encoding='utf-8-sig')))
unique={}
for row in rows:
 key=(row['name'],row.get('gameObject',''),row['status'])
 unique[key]=row
rows=list(unique.values())
(r/'results.json').write_text(json.dumps(rows,ensure_ascii=False,indent=2),encoding='utf-8')
expected=json.loads((r/'model-map.json').read_text(encoding='utf-8-sig'))
missing={x['name'] for x in expected}-{x['name'] for x in rows}
print({'results':len(rows),'bundles_accounted':len({x['name'] for x in rows}),'unaccounted':list(missing),'ok':sum(x['status']=='ok' for x in rows),'failed':sum(x['status']=='failed' for x in rows)})
if missing:raise SystemExit(1)
