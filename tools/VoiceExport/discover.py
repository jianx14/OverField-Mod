import sys,json,collections,re
from pathlib import Path
root=Path(__file__).resolve().parents[2];sys.path.insert(0,str(root/'tools/ModelExport'))
from map_models import parse_manifest
out=root/'artifacts/voice-export-20261211';out.mkdir(parents=True,exist_ok=True)
game=Path('D:/TapTap/PC Games/176228/launcher_Data')
m=parse_manifest(game/'yoo/DefaultPackage/ManifestFiles/PackageManifest_DefaultPackage_2026-11-25-19-54-41.bytes')
assets=[a for a in m['assets'] if re.search('voice|vocal|dialog|语音|配音|sound|audio',a['asset_path'],re.I)]
bundles=[b for b in m['bundles'] if re.search('voice|vocal|dialog|语音|配音|sound|audio',b['name'],re.I)]
(out/'discovery.json').write_text(json.dumps({'manifest':m['version'],'assets':assets,'bundles':bundles},ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps({'assets':len(assets),'bundles':len(bundles),'path_groups':collections.Counter('/'.join(a['asset_path'].split('/')[:6]) for a in assets),'examples':[a['asset_path'] for a in assets[:40]],'bundle_examples':[b['name'] for b in bundles[:35]]},ensure_ascii=False,indent=2))
