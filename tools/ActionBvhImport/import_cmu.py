"""Convert an upper-body CMU-format BVH to the mod's directional arm tracks."""
import argparse
import json
import math
import re
from pathlib import Path


def subtract(a, b):
    return tuple(x - y for x, y in zip(a, b))


def dot(a, b):
    return sum(x * y for x, y in zip(a, b))


def unit(a):
    length = math.sqrt(dot(a, a))
    if length < 1e-6:
        raise ValueError('Cannot normalize a zero-length bone or heading')
    return tuple(v / length for v in a)


def multiply(a, b):
    return tuple(tuple(dot(row, col) for col in zip(*b)) for row in a)


def rotation(axis, degrees):
    c, s = math.cos(math.radians(degrees)), math.sin(math.radians(degrees))
    return {'X': ((1, 0, 0), (0, c, -s), (0, s, c)),
            'Y': ((c, 0, s), (0, 1, 0), (-s, 0, c)),
            'Z': ((c, -s, 0), (s, c, 0), (0, 0, 1))}[axis]


def parse_bvh(text):
    hierarchy, motion = re.split(r'^MOTION\s*$', text, flags=re.M)
    tokens = iter(re.findall(r'[^\s{}]+|[{}]', hierarchy))
    joints = []

    def expect(token):
        if next(tokens) != token:
            raise ValueError(f'Expected {token}')

    def joint(parent, name):
        expect('{')
        expect('OFFSET')
        offset = tuple(float(next(tokens)) for _ in range(3))
        expect('CHANNELS')
        channels = tuple(next(tokens) for _ in range(int(next(tokens))))
        joints.append((name, parent, offset, channels))
        while (item := next(tokens)) != '}':
            if item == 'JOINT':
                joint(name, next(tokens))
            elif item == 'End':
                expect('Site')
                expect('{')
                expect('OFFSET')
                for _ in range(3):
                    float(next(tokens))
                expect('}')
            else:
                raise ValueError(f'Unexpected hierarchy token {item}')

    expect('HIERARCHY')
    expect('ROOT')
    joint(None, next(tokens))
    count, period, *rows = motion.strip().splitlines()
    if not count.startswith('Frames:') or not period.startswith('Frame Time:'):
        raise ValueError('Invalid BVH motion header')
    frame_count = int(count.split(':', 1)[1])
    step = float(period.split(':', 1)[1])
    frames = [tuple(map(float, row.split())) for row in rows]
    channel_count = sum(len(j[3]) for j in joints)
    if frame_count != len(frames) or any(len(row) != channel_count for row in frames):
        raise ValueError('BVH frame/channel count mismatch')
    if not math.isfinite(step) or step <= 0:
        raise ValueError('Invalid BVH frame time')
    return joints, frames, step


def directions(joints, frame, sides):
    identity = ((1, 0, 0), (0, 1, 0), (0, 0, 1))
    world = {None: ((0, 0, 0), identity)}
    values = iter(frame)
    for name, parent, offset, channels in joints:
        parent_position, parent_rotation = world[parent]
        translation, local_rotation = list(offset), identity
        for channel in channels:
            value = next(values)
            if channel.endswith('rotation'):
                local_rotation = multiply(local_rotation, rotation(channel[0], value))
            else:
                translation['XYZ'.index(channel[0])] += value
        point = tuple(p + dot(row, translation) for p, row in zip(parent_position, parent_rotation))
        world[name] = point, multiply(parent_rotation, local_rotation)

    # CMU uses a right-handed Y-up skeleton. Build the horizontal heading from
    # its hips, then express the bone vectors as avatar right / up / forward.
    hip_line = subtract(world['RightUpLeg'][0], world['LeftUpLeg'][0])
    right = unit((hip_line[0], 0, hip_line[2]))
    forward = (right[2], 0, -right[0])
    tracks = {}
    for side in sides:
        title = side.capitalize()
        shoulder, elbow, hand = (world[title + bone][0] for bone in ('Arm', 'ForeArm', 'Hand'))
        for track, a, b in (('Upper', shoulder, elbow), ('Lower', elbow, hand)):
            v = unit(subtract(b, a))
            tracks[side + track] = (dot(v, right), v[1], dot(v, forward))
    return tracks


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('input', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--id', default='wave')
    parser.add_argument('--side', choices=('left', 'right', 'both'), default='right')
    parser.add_argument('--start-frame', type=int, default=0)
    parser.add_argument('--end-frame', type=int, help='Inclusive. Defaults to the final source frame.')
    parser.add_argument('--stride', type=int, default=8)
    args = parser.parse_args()
    joints, frames, period = parse_bvh(args.input.read_text(encoding='utf-8-sig'))
    first = args.start_frame
    last = args.end_frame if args.end_frame is not None else len(frames) - 1
    if not (0 <= first < last < len(frames)) or args.stride < 1:
        parser.error('Invalid frame range or stride')
    indices = list(range(first, last, args.stride)) + [last]
    duration = round((last - first) * period, 5)
    if (not re.fullmatch(r'[a-z0-9_-]{1,32}', args.id)
            or not 0.2 <= duration <= 30 or len(indices) > 600):
        parser.error('Invalid action ID, duration or number of sampled keys')
    sides = ('left', 'right') if args.side == 'both' else (args.side,)
    tracks = {}
    for i in indices:
        time = round((i - first) * period, 5)
        for name, vector in directions(joints, frames[i], sides).items():
            tracks.setdefault(name, []).append([time, *(round(v, 5) for v in vector)])
    fade = min(0.24, duration / 2)
    lines = ['{', '  "schema": 1,', '  "actions": [', '    {',
             f'      "id": "{args.id}",', f'      "duration": {duration},',
             f'      "fade": {fade},', '      "tracks": {']
    for index, (name, keys) in enumerate(tracks.items()):
        lines.append(f'        "{name}": [')
        lines.append(',\n'.join('          ' + json.dumps(key) for key in keys))
        lines.append('        ]' + (',' if index < len(tracks) - 1 else ''))
    lines += ['      }', '    }', '  ]', '}']
    args.output.write_bytes(('\n'.join(lines) + '\n').encode('utf-8'))


if __name__ == '__main__':
    main()
