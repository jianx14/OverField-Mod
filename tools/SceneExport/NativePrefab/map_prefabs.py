"""Map locally installed original Unity prefab paths to YooAsset bundles."""
import argparse
from functools import lru_cache
import importlib.util
import json
from pathlib import Path
import re


MAPPER = Path(__file__).resolve().parents[2] / 'ModelExport' / 'map_models.py'
spec = importlib.util.spec_from_file_location('map_models', MAPPER)
mapper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mapper)

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--game-data', type=Path, default=mapper.DEFAULT_GAME)
parser.add_argument('--output', type=Path, required=True)
parser.add_argument('--include', action='append', required=True, help='Regex applied to full prefab paths')
args = parser.parse_args()

game = args.game_data.resolve()
manifest_dir = game / 'yoo/DefaultPackage/ManifestFiles'
version = (manifest_dir / 'PackageManifest_DefaultPackage.version').read_text(encoding='utf-8-sig').strip()
manifest_path = manifest_dir / f'PackageManifest_DefaultPackage_{version}.bytes'
manifest = mapper.parse_manifest(manifest_path)
bundles = manifest['bundles']
patterns = [re.compile(pattern, re.IGNORECASE) for pattern in args.include]


@lru_cache(None)
def locate(bundle_id):
    bundle = bundles[bundle_id]
    digest = bundle['hash']
    candidates = [game / 'StreamingAssets/yoo/DefaultPackage' / f'{digest}.bundle',
                  game / 'yoo/DefaultPackage/CacheFiles' / digest[:2] / digest / '__data']
    return next((str(path) for path in candidates if path.is_file() and path.stat().st_size == bundle['size']), None)


def closure(bundle_id):
    seen = set()
    pending = [bundle_id]
    while pending:
        current = pending.pop()
        if current not in seen:
            seen.add(current)
            pending.extend(bundles[current]['dependency_ids'])
    return [bundle_id] + sorted(seen - {bundle_id})


selected = {}
for asset in manifest['assets']:
    path = asset['asset_path']
    if path.lower().endswith('.prefab') and any(pattern.search(path) for pattern in patterns):
        selected.setdefault(asset['bundle_id'], []).append(path)

if not selected:
    parser.error('include filters matched no prefabs')

groups = []
for bundle_id, paths in sorted(selected.items()):
    links = closure(bundle_id)
    bundle = bundles[bundle_id]
    groups.append(dict(bundleId=bundle_id, bundle=bundle['name'], hash=bundle['hash'],
                       source=locate(bundle_id), loadFiles=[locate(link) for link in links],
                       missing=[bundles[link]['name'] for link in links if not locate(link)],
                       totalBytes=sum(bundles[link]['size'] for link in links), assetPaths=sorted(set(paths))))

args.output.mkdir(parents=True, exist_ok=True)
result = dict(package=manifest['package'], version=manifest['version'], verify='size', groups=groups)
(args.output / 'native-prefab-map.json').write_text(json.dumps(result, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
print(f'{sum(len(group["assetPaths"]) for group in groups)} prefab paths in {len(groups)} bundles, '
      f'{sum(bool(group["missing"]) for group in groups)} incomplete dependency closures', flush=True)
