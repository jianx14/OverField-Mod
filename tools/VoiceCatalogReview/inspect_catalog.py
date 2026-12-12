"""Read-only manifest reconnaissance. Writes only audit outputs."""
import sys,json,collections,importlib.util
from pathlib import Path
sys.dont_write_bytecode=True
root=Path(__file__).resolve().parents[2]
spec=importlib.util.spec_from_file_location('model_mapper',root/'tools/ModelExport/map_models.py')
mod=importlib.util.module_from_spec(spec);spec.loader.exec_module(mod)
m=mod.parse_manifest(Path('D:/TapTap/PC Games/176228/launcher_Data/yoo/DefaultPackage/ManifestFiles/PackageManifest_DefaultPackage_2026-11-25-19-54-41.bytes'))
out=root/'artifacts/voice-catalog-review-20261211';out.mkdir(parents=True,exist_ok=True)
voice=[a for a in m['assets'] if 'voice' in a['asset_path'].lower()]
audio=[a for a in m['assets'] if Path(a['asset_path']).suffix.lower() in ('.mp3','.wav','.ogg','.aif','.aiff','.flac','.m4a','.aac','.wem','.bank')]
result={'manifest_version':m['version'],'total_assets':len(m['assets']),'total_bundles':len(m['bundles']),'voice_assets':len(voice),'voice_primary_bundle_count':len(set(a['bundle_id'] for a in voice)), 'voice_prefixes':dict(collections.Counter('/'.join(a['asset_path'].split('/')[:6]) for a in voice)),'audio_nonvoice':[a for a in audio if a not in voice], 'voice_named_bundles':[b for b in m['bundles'] if 'voice' in b['name'].lower()], 'config_assets':[a for a in m['assets'] if any(t in a['asset_path'].lower() for t in ['characterconfig','roleconfig','voicedata','voiceconfig','character.json','role.json'])]}
(out/'recon.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps({k:v for k,v in result.items() if k not in ['audio_nonvoice','voice_named_bundles','config_assets']},ensure_ascii=False,indent=2))
print('NONVOICE_AUDIO',len(result['audio_nonvoice']),'CONFIG',len(result['config_assets']))
