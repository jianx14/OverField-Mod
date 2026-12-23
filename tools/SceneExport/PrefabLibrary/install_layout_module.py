"""Install or restore only the local map module cache entry, with the game closed."""

import argparse
from datetime import datetime
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile


MODULE = 'map_hot_update'
DLL = MODULE + '.dll'
MARKER = 'use-local-layout-module'
DEFAULT_BUILD = Path(__file__).resolve().parents[3] / 'artifacts/MapLayoutRuntime'


def read_json(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def json_bytes(value):
    return (json.dumps(value, indent=2, ensure_ascii=False) + '\n').encode('utf-8')


def module_entry(manifest):
    matches = [entry for entry in manifest['modules'] if entry['id'] == MODULE]
    if len(matches) != 1:
        raise ValueError(f'Expected one {MODULE} entry, found {len(matches)}')
    return matches[0]


def write_atomic(path, data):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
        temp = Path(stream.name)
    try:
        temp.write_bytes(data)
        temp.replace(path)
    finally:
        temp.unlink(missing_ok=True)


def update(cache, payload, apply_entry, marker):
    manifest_path = cache / 'manifest.json'
    manifest_bytes = manifest_path.read_bytes()
    manifest = read_json(manifest_path)
    previous_entry = module_entry(manifest)
    dll_path, marker_path = cache / DLL, cache / MARKER
    previous_dll = dll_path.read_bytes()
    previous_marker = marker_path.read_bytes() if marker_path.exists() else None
    if hashlib.sha256(payload).hexdigest() != apply_entry['hash'].lower():
        raise ValueError('Module DLL does not match its cache entry hash')

    backup = cache / 'map-layout-backups' / datetime.now().strftime('%Y%m%d-%H%M%S-%f')
    backup.mkdir(parents=True, exist_ok=False)
    (backup / DLL).write_bytes(previous_dll)
    (backup / 'manifest.json').write_bytes(manifest_bytes)
    if previous_marker is not None:
        (backup / MARKER).write_bytes(previous_marker)

    def set_marker(data):
        if data is None:
            marker_path.unlink(missing_ok=True)
        else:
            write_atomic(marker_path, data)

    manifest['modules'][manifest['modules'].index(previous_entry)] = apply_entry
    try:
        write_atomic(dll_path, payload)
        set_marker(marker)
        write_atomic(manifest_path, json_bytes(manifest))
    except OSError:
        write_atomic(dll_path, previous_dll)
        set_marker(previous_marker)
        raise
    return backup


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('game_root', type=Path)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--build', type=Path, default=DEFAULT_BUILD)
    mode.add_argument('--restore', type=Path)
    args = parser.parse_args()
    active = subprocess.check_output(['tasklist.exe', '/FI', 'IMAGENAME eq launcher.exe', '/FO', 'CSV', '/NH'])
    if b'"launcher.exe"' in active.lower():
        parser.exit(1, '请退出游戏后再安装或恢复地图模块。\n')

    cache = args.game_root.resolve() / 'Mods/cache'
    if args.restore:
        backup = args.restore.resolve()
        if backup.parent != cache / 'map-layout-backups':
            parser.error('--restore must refer to a backup under this game installation')
        entry = module_entry(read_json(backup / 'manifest.json'))
        marker = (backup / MARKER).read_bytes() if (backup / MARKER).exists() else None
        payload = (backup / DLL).read_bytes()
    else:
        entry = module_entry(read_json(args.build / 'version.json'))
        payload = (args.build / 'MapHotUpdateModule.dll').read_bytes()
        marker = b'Use the locally installed Unity map layout module.\n'
    previous = update(cache, payload, entry, marker)
    print(f'{MODULE} v{entry["version"]} is ready for the next launch. Backup: {previous}')


if __name__ == '__main__':
    main()
