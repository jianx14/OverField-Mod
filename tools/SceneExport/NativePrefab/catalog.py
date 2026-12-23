"""Consolidate exact-path preview results into a portable native prefab catalog."""
import argparse
from collections import Counter
import json
from pathlib import Path


def read_json(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('staging', type=Path)
parser.add_argument('--partial', action='store_true', help='Write a separate catalog while bundle reports are still appearing')
args = parser.parse_args()
root = args.staging.resolve()
source = read_json(root / 'native-prefab-map.json')
output = []
for group in source['groups']:
    report_path = root / 'results' / f'{group["bundleId"]}.json'
    if not report_path.is_file():
        if args.partial:
            continue
        parser.error(f'group {group["bundleId"]} has no report')
    report = read_json(report_path)
    for key in ('package', 'version'):
        if report[key] != source[key]:
            parser.error(f'group {group["bundleId"]} report has mismatched {key}')
    if report['hash'] != group['hash'] or report['bundleId'] != group['bundleId'] or sorted(
            row['assetPath'] for row in report['results']) != sorted(group['assetPaths']):
        parser.error(f'group {group["bundleId"]} report does not match the selected source assets')
    inspection_path = root / 'inspection' / report_path.name
    transforms = {}
    if inspection_path.is_file():
        inspection = read_json(inspection_path)
        if all(inspection[key] == report[key] for key in ('package', 'version', 'bundleId', 'hash')):
            transforms = {entry['assetPath']: entry['sourceRoot'] for entry in inspection['results']
                          if entry['status'] == 'inspected'}
    for row in report['results']:
        if row['container'] and row['container'].casefold() != row['assetPath'].casefold():
            parser.error(f'container path differs from the manifest path for {row["assetPath"]}')
        if row['status'] == 'preview_exported':
            preview = root / row['preview']
            with preview.open('rb') as stream:
                if stream.read(23) != b'Kaydara FBX Binary  \x00\x1a\x00' or row['vertices'] <= 0:
                    parser.error(f'invalid FBX preview for {row["assetPath"]}')
        output.append(dict(row, sourceRoot=row.get('sourceRoot') or transforms.get(row['assetPath']),
                           bundleId=group['bundleId'], bundleHash=group['hash']))

output.sort(key=lambda row: row['assetPath'].casefold())
paths = [row['assetPath'] for row in output]
if len(paths) != len(set(paths)):
    parser.error('duplicate manifest asset path')
counts = dict(Counter(row['status'] for row in output))
catalog = dict(package=source['package'], packageVersion=source['version'], counts=counts, assets=output)
name = 'native-prefab-catalog.partial.json' if args.partial else 'native-prefab-catalog.json'
temporary_path = root / (name + '.tmp')
temporary_path.write_text(json.dumps(catalog, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
temporary_path.replace(root / name)
print(json.dumps(counts), flush=True)
