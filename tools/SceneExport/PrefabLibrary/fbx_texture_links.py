"""Inventory the direct diffuse and normal texture links in exported binary FBXs."""

from __future__ import annotations

import argparse
import json
import struct
import sys
from pathlib import Path


WORKSPACE = Path(__file__).resolve().parents[3]
DEFAULT_ROOTS = (
    WORKSPACE / "artifacts/furniture-export-20261210/models",
    WORKSPACE / "artifacts/model-export-20261122/models",
)
MAGIC = b"Kaydara FBX Binary  \x00\x1a\x00"
CHANNELS = {"DiffuseColor": "diffuse", "Bump": "bump", "NormalMap": "normal"}
SCALAR_FORMATS = {"Y": "<h", "C": "<?", "I": "<i", "F": "<f", "D": "<d", "L": "<q"}


def read_links(path: str | Path) -> list[dict[str, str | None]]:
    """Return each source material in FBX order, with nulls for unlinked channels.

    Material names and relative texture filenames retain the source spelling.
    Only direct Texture-to-Material connections are included.
    """
    path = Path(path)
    data = path.read_bytes()
    if not data.startswith(MAGIC) or len(data) < 27:
        raise ValueError(f"{path}: expected a binary FBX header")
    version = struct.unpack_from("<I", data, len(MAGIC))[0]
    header = struct.Struct("<QQQB" if version >= 7500 else "<IIIB")

    def nodes(start, limit):
        while start + header.size <= limit:
            end, count, prop_size, name_size = header.unpack_from(data, start)
            if end == 0:
                break
            name_start = start + header.size
            props_start = name_start + name_size
            children_start = props_start + prop_size
            if end <= start or not children_start <= end <= limit:
                raise ValueError(f"{path}: invalid FBX node boundary at byte {start}")
            name = data[name_start:props_start].decode("utf-8")
            yield name, props_start, count, children_start, end
            start = end

    def properties(start, count, limit):
        values = []
        for _ in range(count):
            if start >= limit:
                raise ValueError(f"{path}: truncated FBX properties")
            code = chr(data[start])
            start += 1
            if code in SCALAR_FORMATS:
                fmt = SCALAR_FORMATS[code]
                value = struct.unpack_from(fmt, data, start)[0]
                start += struct.calcsize(fmt)
            elif code in "SR":
                size = struct.unpack_from("<I", data, start)[0]
                start += 4
                value = data[start:start + size].decode("utf-8") if code == "S" else None
                start += size
            elif code in "fdilbc":
                size = struct.unpack_from("<I", data, start + 8)[0]
                start += 12 + size
                value = None
            else:
                raise ValueError(f"{path}: unknown FBX property type {code!r}")
            values.append(value)
        if start != limit:
            raise ValueError(f"{path}: invalid FBX property length")
        return values

    materials = {}
    textures = {}
    connections = []
    for section, _, _, children, end in nodes(27, len(data)):
        if section == "Objects":
            for kind, start, count, children_start, obj_end in nodes(children, end):
                if kind == "Material":
                    object_id, qualified_name, *_ = properties(start, count, children_start)
                    # Binary FBX appends a NUL + SOH class separator and class name.
                    name = qualified_name.split("\x00\x01", 1)[0]
                    materials[object_id] = {"material": name, "diffuse": None, "bump": None, "normal": None}
                elif kind == "Texture":
                    object_id, *_ = properties(start, count, children_start)
                    filenames = {}
                    for key, start, count, props_end, _ in nodes(children_start, obj_end):
                        if key in ("RelativeFilename", "FileName") and count:
                            filenames[key] = properties(start, count, props_end)[0]
                    textures[object_id] = filenames.get("RelativeFilename") or filenames.get("FileName")
        elif section == "Connections":
            for kind, start, count, props_end, _ in nodes(children, end):
                if kind == "C":
                    connection = properties(start, count, props_end)
                    if len(connection) == 4 and connection[0] == "OP":
                        connections.append(connection[1:])

    for texture_id, material_id, property_name in connections:
        channel = CHANNELS.get(property_name)
        texture = textures.get(texture_id)
        material = materials.get(material_id)
        if channel and texture and material is not None:
            previous = material[channel]
            if previous is not None and previous != texture:
                raise ValueError(
                    f"{path}: material {material['material']!r} has multiple {property_name} textures"
                )
            material[channel] = texture
    return list(materials.values())


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "inputs", nargs="*", type=Path, metavar="FBX_OR_DIR",
        help="FBX files or directories to scan recursively (defaults to furniture and base characters)",
    )
    parser.add_argument("-o", "--output", type=Path, help="write UTF-8 JSON to this file (default: stdout)")
    args = parser.parse_args(argv)

    paths = set()
    for source in args.inputs or DEFAULT_ROOTS:
        if source.is_dir():
            paths.update(path.resolve() for path in source.rglob("*.fbx"))
        elif source.is_file() and source.suffix.lower() == ".fbx":
            paths.add(source.resolve())
        else:
            parser.error(f"expected an FBX file or directory: {source}")
    if not paths:
        parser.error("no FBX files found")

    inventory = {}
    for path in sorted(paths):
        try:
            key = path.relative_to(WORKSPACE)
        except ValueError:
            key = path
        inventory[key.as_posix()] = read_links(path)
    output = json.dumps(inventory, ensure_ascii=False, indent=2) + "\n"
    if args.output is not None:
        args.output.write_text(output, encoding="utf-8")
    else:
        sys.stdout.buffer.write(output.encode("utf-8"))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
