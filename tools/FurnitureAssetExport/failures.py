from pathlib import Path
import json
r=Path(__file__).resolve().parents[2]/'artifacts/furniture-export-20261210'
for p in [r/'results.json',*sorted((r/'workers').glob('part*/results.json'))]:
 for x in json.loads(p.read_text(encoding='utf-8-sig')):
  if x['status']=='failed':print(json.dumps(x,ensure_ascii=False))
