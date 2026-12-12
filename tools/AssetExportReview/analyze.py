import sys,json,collections
from pathlib import Path
root=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(root/'tools/ModelExport'))
from map_models import parse_manifest
m=parse_manifest(Path('D:/TapTap/PC Games/176228/launcher_Data/yoo/DefaultPackage/ManifestFiles/PackageManifest_DefaultPackage_2026-11-25-19-54-41.bytes'))
model=[b for b in m['bundles'] if 'model_character_' in b['name']]
patterns=['fashion','hair','hat','pend','cloth','costume','avatar','accessor','furniture']
report={'model_categories':dict(collections.Counter(b['name'].split('model_character_')[-1].split('_')[0] for b in model)),'bundles_by_keyword':{k:[b['name'] for b in m['bundles'] if k in b['name']] for k in patterns},'asset_examples':{k:[a['asset_path'] for a in m['assets'] if k in a['asset_path'].lower()][:12] for k in patterns}}
out=root/'artifacts/asset-export-review-20261210';out.mkdir(parents=True,exist_ok=True)
(out/'coverage-discovery.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps({'model_categories':report['model_categories'],'keyword_bundle_counts':{k:len(v) for k,v in report['bundles_by_keyword'].items()},'asset_examples':report['asset_examples']},ensure_ascii=False,indent=2))
