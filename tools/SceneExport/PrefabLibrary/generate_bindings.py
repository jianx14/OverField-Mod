"""Regenerate GamePrefabLibrary authoring bindings from the installed game and export reports."""

from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import hashlib
import json
from math import isclose
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys
import tempfile
import zlib

HERE = Path(__file__).resolve().parent
WORKSPACE = HERE.parents[2]
PROJECT = WORKSPACE / 'artifacts/GamePrefabLibrary'
DONOR = HERE.parent / 'UnityProject/Assets/Scenes/ExportedScene.unity'
PACKAGE = 'DefaultPackage'
SCENE = 'Assets/Scenes/Home/Scene/Home_Day_001_Modify.unity'
HELPER = HERE / 'SceneHierarchy/SceneHierarchy.csproj'
sys.path.insert(0, str(HERE.parents[1] / 'ModelExport'))
from map_models import DEFAULT_GAME, parse_manifest


def load_json(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def json_bytes(value):
    # Canonical encoding and newlines on every host.
    return (json.dumps(value, ensure_ascii=False, indent=2) + '\n').encode('utf-8')


def write_json(path, value):
    with tempfile.NamedTemporaryFile(dir=path.parent, prefix=f'{path.name}.', suffix='.tmp', delete=False) as stream:
        staged = Path(stream.name)
        stream.write(json_bytes(value))
    try:
        staged.replace(path)
    finally:
        staged.unlink(missing_ok=True)


def unique_index(rows, field):
    indexed = {}
    for row in rows:
        key = row[field]
        if key in indexed:
            raise ValueError(f'Duplicate {field}: {key}')
        indexed[key] = row
    return indexed


def installed_manifest(game, explicit):
    directory = game / 'yoo' / PACKAGE / 'ManifestFiles'
    if explicit is None:
        stem = f'PackageManifest_{PACKAGE}'
        version = (directory / f'{stem}.version').read_text(encoding='utf-8-sig').strip()
        if not re.fullmatch(r'[0-9-]+', version):
            raise ValueError(f'Unexpected installed version: {version!r}')
        explicit = directory / f'{stem}_{version}.bytes'
    manifest = parse_manifest(explicit)
    if manifest['package'] != PACKAGE:
        raise ValueError(f'Expected package {PACKAGE}, got {manifest["package"]}')
    return manifest


def checked_bundle(game, bundle):
    digest = bundle['hash']
    candidates = (
        game / 'StreamingAssets/yoo' / PACKAGE / f'{digest}.bundle',
        game / 'yoo' / PACKAGE / 'CacheFiles' / digest[:2] / digest / '__data',
    )
    expected_crc = int.from_bytes(bytes.fromhex(bundle['crc']), 'little')
    for candidate in candidates:
        if not candidate.is_file() or candidate.stat().st_size != bundle['size']:
            continue
        md5, crc = hashlib.md5(), 0
        with candidate.open('rb') as stream:
            for block in iter(lambda: stream.read(1024 * 1024), b''):
                md5.update(block)
                crc = zlib.crc32(block, crc)
        if md5.hexdigest() == digest and crc == expected_crc:
            return candidate.resolve()
    return None


def inspect_bundle(mode, source, temporary):
    output = temporary / f'{mode}-inspected.json'
    helper_dll = HELPER.parent / 'bin/Release/net6.0/SceneHierarchy.dll'
    subprocess.run(['dotnet', str(helper_dll), mode, str(source), str(output)], check=True)
    return load_json(output)


def donor_tree(path):
    """Read the Unity YAML object names and transform links without opening Unity."""
    names, transforms = {}, {}
    header = re.compile(r'--- !u!(1|4|224) &(-?\d+)$')
    ref = re.compile(r'\{fileID: (-?\d+)\}$')
    kind = None
    with path.open(encoding='utf-8-sig') as stream:
        for raw in stream:
            line = raw.rstrip('\r\n')
            if line.startswith('--- '):
                match = header.fullmatch(line)
                kind = match[1] if match else None
                if kind:
                    node_id = int(match[2])
                    if kind != '1':
                        node = transforms[node_id] = {'transform': node_id}
            elif kind == '1' and line.startswith('  m_Name: '):
                value = line[10:]
                if value.startswith('"'):
                    value = json.loads(value)
                elif value.startswith("'"):
                    value = value[1:-1].replace("''", "'")
                names[node_id] = value
            elif kind in ('4', '224') and line.startswith('  m_'):
                key, _, value = line[4:].partition(': ')
                if key in ('GameObject', 'Father'):
                    node['gameObject' if key == 'GameObject' else 'parent'] = int(ref.fullmatch(value)[1])
                elif key in ('LocalPosition', 'LocalScale'):
                    node['position' if key == 'LocalPosition' else 'scale'] = [
                        float(component.split(': ')[1]) for component in value[1:-1].split(', ')
                    ]
    children = defaultdict(list)
    for node in transforms.values():
        node['name'] = names[node['gameObject']]
        children[node['parent']].append(node)
    return children


def scene_tree(levels):
    name = 'BuildPlayer-' + PurePosixPath(SCENE).stem
    level = unique_index(levels, 'name')[name]
    nodes = unique_index(level['nodes'], 'transform')
    children = defaultdict(list)
    for node in nodes.values():
        if node['parentFile'] or (node['parent'] and node['parent'] not in nodes):
            raise ValueError(f'Unresolved parent for scene transform {node["transform"]}')
        children[node['parent']].append(node)
    for parent, siblings in children.items():
        if parent and sorted((0, x['transform']) for x in siblings) != sorted(map(tuple, nodes[parent]['children'])):
            raise ValueError(f'Inconsistent children for scene transform {parent}')
    if any(n['children'] and not children[n['transform']] for n in nodes.values()):
        raise ValueError('Unresolved serialized children')
    return children


def matches_transform(donor, game):
    # The scene FBXs import at 0.01 translation units per original Unity unit.
    return all(isclose(a, b * factor, abs_tol=0.00001, rel_tol=0.0001)
               for key, factor in (('position', 0.01), ('scale', 1))
               for a, b in zip(donor[key], game[key]))


def matches_name(donor, direct):
    # Unity's imported names can be normalized and duplicate FBX names gain suffixes.
    # A plausible imported spelling only nominates a candidate. Transform and
    # unique source sibling checks are both required before using the original name.
    for variant in {direct, re.sub(r'[/\\:\x00-\x1f]', '_', direct)}:
        if donor == variant or re.fullmatch(re.escape(variant) + r'(?:_\d+| \d+| \(\d+\))', donor):
            return True
    return False


def resolve_scene(row, donor, original, fbxs):
    parts = row['source'].split('/')
    imported_root = parts[0]
    root_match = re.fullmatch(r'(-?\d+)_(.+)', imported_root)
    if not root_match or imported_root not in fbxs:
        return None, 'missing_donor_root_fbx', imported_root
    donor_roots = [node for node in donor[0] if node['name'] == imported_root]
    game_roots = [node for node in original[0] if node['id'] == int(root_match[1])]
    if len(donor_roots) != 1 or len(game_roots) != 1:
        return None, 'unresolved_scene_root', imported_root
    donor_node, game_node = donor_roots[0], game_roots[0]
    if not matches_name(root_match[2], game_node['name']):
        return None, 'donor_scene_root_name_mismatch', imported_root
    if sum(n['name'] == game_node['name'] for n in original[0]) != 1:
        return None, 'ambiguous_scene_segment', game_node['name']
    exact_path = [game_node['name']]
    for part in parts[1:]:
        donor_siblings = [n for n in donor[donor_node['transform']] if n['name'] == part]
        if len(donor_siblings) != 1:
            return None, 'ambiguous_or_missing_donor_segment', part
        donor_node = donor_siblings[0]
        original_siblings = original[game_node['transform']]
        candidates = [n for n in original_siblings if matches_name(part, n['name']) and matches_transform(donor_node, n)]
        if len(candidates) != 1:
            reason = 'unverified_scene_segment' if not candidates else 'ambiguous_scene_identity'
            return None, reason, part
        game_node = candidates[0]
        if sum(n['name'] == game_node['name'] for n in original_siblings) != 1:
            return None, 'ambiguous_scene_segment', game_node['name']
        exact_path.append(game_node['name'])
    return {'kind': 'scene', 'path': exact_path}, None, None


def export_records(rows, workspace):
    maps = {}
    for row in rows:
        path = PurePosixPath(row['source'])
        if path.parts[0] != 'artifacts' or path.suffix != '.fbx' or '..' in path.parts:
            raise ValueError(f'Invalid model source {path}')
        export_root = workspace.joinpath(*path.parts[:2])
        if export_root not in maps:
            maps[export_root] = (
                unique_index((r for r in load_json(export_root / 'results.json') if r.get('file')), 'file'),
                unique_index(load_json(export_root / 'model-map.json'), 'name'),
            )
        reports, bundle_map = maps[export_root]
        file = workspace.joinpath(*path.parts)
        report = reports.get(PurePosixPath(*path.parts[2:]).as_posix())
        if not report or report['status'] != 'ok' or not file.is_file():
            yield row, None, None
            continue
        with file.open('rb') as stream:
            fbx_header = stream.read(23)
        sidecar = load_json(file.with_name('model-info.json'))
        if any(sidecar.get(k) != report.get(k) for k in ('gameObject', 'name', 'file', 'sourceSerializedFile')):
            raise ValueError(f'Inconsistent export reports for {file}')
        if fbx_header != b'Kaydara FBX Binary  \x00\x1a\x00' or file.stat().st_size != report['bytes']:
            raise ValueError(f'FBX does not match the export report: {file}')
        yield row, report, bundle_map[report['name']]


def resolve_models(rows, workspace, game, manifest, temporary):
    bundles = unique_index(manifest['bundles'], 'name')
    assets = defaultdict(list)
    if manifest['flags'] != [0, 0, 0]:
        raise ValueError(f'Unhandled package location flags: {manifest["flags"]}')
    locations = Counter()
    for asset in manifest['assets']:
        locations[asset['asset_path']] += 1
        if asset['asset_path'].endswith('.prefab'):
            assets[asset['bundle_id']].append(asset)

    records = list(export_records(rows, workspace))
    matching_bundles = {}
    for _, report, old in records:
        if report is None or not report.get('sourceSerializedFile') or report.get('dependencyGeometryFallback'):
            continue
        bundle = bundles.get(old['bundle'])
        if bundle and assets[bundle['id']] and bundle['name'] not in matching_bundles:
            old_digest = re.search(r'([0-9a-f]{32})(?:\.bundle|[/\\]__data)$', old['path'] or '')
            if old_digest and old_digest[1] == bundle['hash']:
                verified = checked_bundle(game, bundle)
                if verified:
                    matching_bundles[bundle['name']] = str(verified)
    input_path = temporary / 'prefab-bundles.json'
    write_json(input_path, matching_bundles)
    containers = inspect_bundle('prefabs', input_path, temporary)

    for row, report, old in records:
        if report is None:
            yield row, None, 'missing_export_fbx_or_report', row['source']
            continue
        bundle = bundles.get(old['bundle'])
        name = report['gameObject']
        if not bundle or not assets[bundle['id']]:
            if old['bundle'].startswith('share_') and old['bundle'].endswith('_meshes.bundle'):
                reason = 'shared_mesh_export_no_verified_prefab'
            elif row['group'] == '角色':
                reason = 'character_model_export_no_verified_prefab'
            else:
                reason = 'no_prefab_asset_in_export_bundle'
            yield row, None, reason, old['bundle']
            continue
        if bundle['name'] not in matching_bundles:
            yield row, None, 'export_bundle_identity_unverified', old['bundle']
            continue
        matches = [c for c in containers[bundle['name']] if c['name'] == name and c['isRoot'] and c['sameNameRoots'] == 1 and
                   c['serializedFile'] == report.get('sourceSerializedFile')]
        identities = {(c['serializedFile'], c['id']) for c in matches}
        asset_paths = {c['assetPath'].lower() for c in matches}
        candidates = [a for a in assets[bundle['id']] if a['asset_path'].lower() in asset_paths and
                      a['asset_path'] in old['assets']]
        if len(identities) != 1 or len(candidates) != 1 or report.get('dependencyGeometryFallback'):
            yield row, None, 'export_root_has_no_unique_prefab_container', name
            continue
        asset = candidates[0]
        location = asset['asset_path']
        if not location or locations[location] != 1:
            yield row, None, 'non_unique_prefab_location', location
            continue
        yield row, {'kind': 'prefab', 'key': location, 'package': manifest['package']}, None, None


def generate(project, donor_path, workspace, game, manifest, temporary):
    scene_assets = [a for a in manifest['assets'] if a['asset_path'] == SCENE]
    if len(scene_assets) != 1:
        raise ValueError(f'Expected one manifest record for {SCENE}')
    scene_bundle = manifest['bundles'][scene_assets[0]['bundle_id']]
    source_file = checked_bundle(game, scene_bundle)
    if not source_file:
        raise ValueError(f'No installed scene bundle matches manifest hash and CRC: {scene_bundle["hash"]}')
    original = scene_tree(inspect_bundle('scene', source_file, temporary))
    donor = donor_tree(donor_path)
    fbxs = unique_index(({'stem': p.stem, 'path': p} for p in (project / 'Assets/Imported').rglob('*.fbx')), 'stem')
    models = load_json(project / 'models-prefabs.json')['prefabs']
    scenery = load_json(project / 'scenery-prefabs.json')['prefabs']
    indexed = unique_index(models + scenery, 'prefab')
    existing = {p.relative_to(project).as_posix() for p in (project / 'Assets/Prefabs').rglob('*.prefab')}
    native_catalog = project / 'Assets/Editor/MapLayoutBindingsNative.json'
    native = unique_index(load_json(native_catalog)['bindings'], 'prefab') if native_catalog.is_file() else {}
    if set(indexed) - existing:
        raise ValueError(f'Builder indices refer to missing prefab files: {sorted(set(indexed) - existing)[:5]}')
    if set(indexed) & set(native) or set(native) - existing:
        raise ValueError('Native mappings overlap legacy entries or refer to missing prefab files')

    outcomes = list(resolve_models(models, workspace, game, manifest, temporary))
    outcomes.extend((row, *resolve_scene(row, donor, original, fbxs)) for row in scenery)
    bindings, unknown = [], []
    for row, source, reason, detail in sorted(outcomes, key=lambda outcome: outcome[0]['prefab']):
        if source:
            # The legacy scene and furniture previews use FBX centimeters.
            bindings.append({'prefab': row['prefab'], 'source': source, 'previewUnitsPerGameUnit': 0.01})
        else:
            unknown.append({'prefab': row['prefab'], 'exportSource': row['source'], 'reason': reason, 'detail': detail})
    unknown.extend({'prefab': prefab, 'reason': 'missing_builder_index'} for prefab in sorted(existing - set(indexed) - set(native)))
    unknown.sort(key=lambda row: row['prefab'])
    classified = unique_index(bindings + unknown + list(native.values()), 'prefab')
    if set(classified) != existing:
        raise ValueError('Bindings and unknowns do not cover the prefab inventory')
    stats = {
        'prefabs': len(existing), 'bound': len(bindings) + len(native), 'unknown': len(unknown),
        'byKind': dict(sorted(Counter(b['source']['kind'] for b in bindings + list(native.values())).items())),
        'unknownReasons': dict(sorted(Counter(u['reason'] for u in unknown).items())),
    }
    return {'bindings': bindings}, {
        'package': manifest['package'], 'version': manifest['version'],
        'scene': SCENE, 'sceneBundleHash': scene_bundle['hash'], 'counts': stats, 'unknown': unknown,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--game-data', type=Path, default=DEFAULT_GAME)
    parser.add_argument('--manifest', type=Path, help='Override the installed package version selector')
    parser.add_argument('--project', type=Path, default=PROJECT)
    parser.add_argument('--donor', type=Path, default=DONOR)
    parser.add_argument('--workspace', type=Path, default=WORKSPACE, help='Root for indexed export FBX paths')
    parser.add_argument('--output', type=Path, help='Defaults to Assets/Editor/MapLayoutBindings.json under the project')
    parser.add_argument('--report', type=Path, help='Defaults to MapLayoutBindings.unknown.json outside Assets')
    parser.add_argument('--check', action='store_true', help='Check that the existing catalog and report match regeneration')
    args = parser.parse_args()
    manifest = installed_manifest(args.game_data, args.manifest)
    subprocess.run(['dotnet', 'build', str(HELPER), '-c', 'Release', '-v', 'quiet'], check=True)
    with tempfile.TemporaryDirectory(prefix='map-layout-bindings-') as directory:
        bindings, report = generate(args.project, args.donor, args.workspace, args.game_data, manifest, Path(directory))
    for path, data in (
        (args.report or args.project / 'MapLayoutBindings.unknown.json', report),
        (args.output or args.project / 'Assets/Editor/MapLayoutBindings.json', bindings),
    ):
        if args.check:
            if not path.is_file() or path.read_bytes() != json_bytes(data):
                raise SystemExit(f'Regeneration differs from {path}')
        else:
            write_json(path, data)
    print(json.dumps(report['counts'], ensure_ascii=False))


if __name__ == '__main__':
    main()
