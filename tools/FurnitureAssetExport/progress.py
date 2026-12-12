from pathlib import Path
import json
r=Path(__file__).resolve().parents[2]/'artifacts/furniture-export-20261210'
rows=json.loads((r/'model-map.json').read_text(encoding='utf-8-sig'))
result=json.loads((r/'results.json').read_text(encoding='utf-8-sig')) if (r/'results.json').exists() else []
print(json.dumps({'candidate_bundles':len(rows),'furniture_prefab_assets':sum(a.lower().endswith('.prefab') and 'furniture' in a.lower() for x in rows for a in x['assets']),'fbx_files':len(list((r/'models').rglob('*.fbx'))),'completed_bundle_rows':len({x['name'] for x in result}),'ok':sum(x['status']=='ok' for x in result),'failures':[x for x in result if x['status']=='failed']},ensure_ascii=False,indent=2))
