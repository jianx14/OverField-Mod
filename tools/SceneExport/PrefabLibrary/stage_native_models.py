"""Copy exact-address model previews into the Unity authoring project."""
import argparse
import json
from pathlib import Path, PurePosixPath

from fbx_texture_links import read_links
from prepare import ARTIFACTS, PROJECT, copy, dump


def safe_name(name):
    for char in '<>:"/\\|?*':
        name = name.replace(char, '_')
    return (name.strip(' .') or '未命名')[:70]


def stage(source, project):
    entries, bindings, seen = [], [], set()
    for report in sorted((source / 'results').glob('*.json')):
        batch = json.loads(report.read_text(encoding='utf-8-sig'))
        for row in batch['results']:
            if row['status'] != 'preview_exported':
                continue
            key = row['assetPath']
            if key.casefold() != row['container'].casefold() or key in seen:
                raise ValueError(f'Invalid or repeated original prefab path: {key}')
            original = PurePosixPath(key)
            name = original.stem.strip('- ') or row['objectName']
            category = original.parent.name
            group = '主题场景' if 'HomeStage' in original.parts else '野外场景道具'
            preview = (source / row['preview']).resolve()
            if source.resolve() not in preview.parents:
                raise ValueError(f'Invalid preview path: {preview}')
            identifier = preview.parent.name
            directory = project / 'Assets/ModelSources' / group / identifier
            target = directory / 'preview.fbx'
            copy(preview, target)
            for texture in preview.parent.glob('*.png'):
                copy(texture, directory / texture.name)
            dump(directory / 'material-links.json', {'materials': read_links(preview)})
            entries.append(dict(model=target.relative_to(project).as_posix(), group=group,
                                category=category, name=name, source=key))
            prefab = f'Assets/Prefabs/{group}/{safe_name(category)}/{safe_name(name)}_{identifier}.prefab'
            bindings.append(dict(prefab=prefab, source=dict(kind='prefab', key=key, package=batch['package']),
                                 previewUnitsPerGameUnit=1.0))
            seen.add(key)
    if not entries:
        raise ValueError(f'No exact-address FBX previews found: {source}')
    dump(project / 'native-model-inventory.json', {'models': entries})
    dump(project / 'Assets/Editor/MapLayoutBindingsNative.json', {'bindings': bindings})
    print(f'Staged {len(entries)} original game prefabs in {project}')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, default=ARTIFACTS / 'native-environment-stage')
    parser.add_argument('--project', type=Path, default=PROJECT)
    args = parser.parse_args()
    stage(args.source.resolve(), args.project.resolve())
