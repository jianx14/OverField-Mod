import argparse
import json
from pathlib import Path
import re
import shutil


HERE = Path(__file__).resolve().parent
WORKSPACE = HERE.parents[2]
ARTIFACTS = WORKSPACE / 'artifacts'
DONOR = HERE.parent / 'UnityProject'
PROJECT = ARTIFACTS / 'GamePrefabLibrary'


def dump(path, content):
    path.write_text(json.dumps(content, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')


def copy(path, destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    if not destination.exists() or destination.stat().st_size != path.stat().st_size:
        shutil.copy2(path, destination)


def base():
    for source in (DONOR / 'ProjectSettings').iterdir():
        if source.is_file() and source.name != 'EditorBuildSettings.asset':
            copy(source, PROJECT / 'ProjectSettings' / source.name)
    for name in ('manifest.json', 'packages-lock.json'):
        source = DONOR / 'Packages' / name
        if source.is_file():
            copy(source, PROJECT / 'Packages' / name)
    target = PROJECT / 'Assets/Editor/PrefabLibraryBuilder.cs'
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(HERE / target.name, target)


def scenery():
    for source in (DONOR / 'Assets/Imported').rglob('*'):
        if source.is_file():
            copy(source, PROJECT / source.relative_to(DONOR))
    copy(DONOR / 'Assets/Imported.meta', PROJECT / 'Assets/Imported.meta')
    for name in ('ExportedScene.unity', 'ExportedScene.unity.meta'):
        copy(DONOR / 'Assets/Scenes' / name, PROJECT / 'Assets/PrefabLibraryInput' / name)


def models(limit):
    from fbx_texture_links import read_links

    inventory = []
    roots = [
        ('家具', ARTIFACTS / 'furniture-export-20261210/models'),
        ('角色', ARTIFACTS / 'model-export-20261122/models'),
    ]
    for group, root in roots:
        files = sorted(root.rglob('*.fbx'), key=lambda path: str(path).casefold())
        if not files:
            raise RuntimeError(f'No source models in {root}')
        for index, source in enumerate(files[:limit], 1):
            if group == '角色' and re.search(r'@Skin_(?:hat|pend)', source.stem, re.IGNORECASE):
                continue
            category = source.relative_to(root).parts[0]
            category = re.sub(r'^assets_resbundle_model_furniture_', '', category)
            category = re.sub(r'^assets_resbundle_model_', '', category)
            category = re.sub(r'^(\d+)([^\d_])', r'\1_\2', category)
            target = PROJECT / f'Assets/ModelSources/{group}/{index:04d}' / source.name
            copy(source, target)
            for texture in source.parent.glob('*.png'):
                copy(texture, target.with_name(texture.name))
            info = source.parent / 'model-info.json'
            metadata = json.loads(info.read_text(encoding='utf-8-sig')) if info.is_file() else {}
            links = read_links(source)
            dump(target.with_name('material-links.json'), {'materials': links})
            inventory.append({'model': target.relative_to(PROJECT).as_posix(), 'group': group, 'category': category,
                              'name': metadata.get('gameObject') or source.stem,
                              'source': source.relative_to(WORKSPACE).as_posix()})
    dump(PROJECT / 'model-inventory.json', {'models': inventory})
    print(f'Staged {len(inventory)} model FBXs at {PROJECT}', flush=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('mode', choices=['scenery', 'models', 'all'])
    parser.add_argument('--limit', type=int)
    parser.add_argument('--project', type=Path)
    args = parser.parse_args()
    if args.project:
        PROJECT = args.project.resolve()
    if args.mode in {'scenery', 'all'}:
        base()
    if args.mode in {'scenery', 'all'}:
        scenery()
    if args.mode in {'models', 'all'}:
        models(args.limit)
