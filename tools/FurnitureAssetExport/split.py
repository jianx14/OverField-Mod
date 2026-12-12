import json
from pathlib import Path
r=Path(__file__).resolve().parents[2]/'artifacts/furniture-export-20261210'
rows=json.loads((r/'model-map.json').read_text(encoding='utf-8-sig'))
results=json.loads((r/'results.json').read_text(encoding='utf-8-sig'))
(r/'initial-results.json').write_text(json.dumps(results,ensure_ascii=False,indent=2),encoding='utf-8')
completed={x['name'] for x in results}
remaining=[x for x in rows if x['name'] not in completed]
for n in range(4):
 d=r/'workers'/f'part{n}';d.mkdir(parents=True,exist_ok=True)
 (d/'model-map.json').write_text(json.dumps(remaining[n::4],ensure_ascii=False,indent=2),encoding='utf-8')
print({'completed_bundles':len(completed),'remaining_bundles':len(remaining)})
