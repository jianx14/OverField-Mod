"""Convert MMD VMD 0002 motion to a schema 2 humanoid action catalog."""

import argparse
from bisect import bisect_left, bisect_right
import heapq
import json
import math
from pathlib import Path
import re
import struct


FPS = 30
IDENTITY = (0.0, 0.0, 0.0, 1.0)
ZERO = (0.0, 0.0, 0.0)
BONE_KEY = struct.Struct('<15sI3f4f64s')
ARM_BONES = ('肩P', '肩', '肩C', '腕', '腕捩', 'ひじ')
SIDES = (('左', 'left', 1), ('右', 'right', -1))
ROOT_BONES = ('全ての親', 'センター', 'グルーブ', '腰')
TORSO_BONES = ('下半身', '上半身', '上半身2', '上半身3', '首', '頭', '両目')
LIMB_BONES = ARM_BONES + ('手捩', '手首', '足', '足D', 'ひざ', 'ひざD', '足首', '足首D',
                         '足IK親', '足IK', 'つま先IK', '足先EX', 'つま先', '目')
FINGERS = (('親指', 'Thumb', 0), ('人指', 'Index', 1), ('中指', 'Middle', 1),
           ('薬指', 'Ring', 1), ('小指', 'Little', 1))
FINGER_JOINTS = ('Proximal', 'Intermediate', 'Distal')
FULL_BONES = (set(ROOT_BONES + TORSO_BONES)
              | {side + name for side, _, _ in SIDES for name in LIMB_BONES}
              | {f'{side}{name}{index}' for side, _, _ in SIDES for name, _, _ in FINGERS
                 for index in range(4)})
WIDE_ASCII = str.maketrans({chr(i + 0xFEE0): chr(i) for i in range(33, 127)})
MAX_KEYS = 600
MAX_OFFSET = 5.0
EXPORT_DECIMALS = 4


def encode_catalog(catalog):
    """Round at serialization so simplification still uses the original samples."""
    def quantize(value):
        if isinstance(value, float):
            return round(value, EXPORT_DECIMALS) or 0
        if isinstance(value, list):
            return [quantize(item) for item in value]
        if isinstance(value, dict):
            return {key: quantize(item) for key, item in value.items()}
        return value

    text = json.dumps(quantize(catalog), ensure_ascii=False, separators=(',', ':'), allow_nan=False)
    return (text + '\n').encode('utf-8')


def dot(a, b):
    return sum(x * y for x, y in zip(a, b))


def unit(v):
    length = math.sqrt(dot(v, v))
    if not math.isfinite(length) or length < 1e-6:
        raise ValueError('Invalid rotation or direction vector')
    return tuple(x / length for x in v)


def multiply(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by,
            aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw,
            aw * bw - ax * bx - ay * by - az * bz)


def inverse(q):
    x, y, z, w = q
    return -x, -y, -z, w


def slerp(a, b, t):
    cosine = dot(a, b)
    if cosine < 0:
        b = tuple(-x for x in b)
        cosine = -cosine
    if cosine > 0.9995:
        return unit(tuple(x + (y - x) * t for x, y in zip(a, b)))
    angle = math.acos(min(1, cosine))
    scale = math.sin(angle)
    return tuple((math.sin((1 - t) * angle) * x + math.sin(t * angle) * y) / scale
                 for x, y in zip(a, b))


def bezier_ratio(t, curve, axis):
    x1, y1, x2, y2 = (min(curve[axis + i], 127) / 127 for i in (0, 4, 8, 12))
    if x1 == y1 and x2 == y2:
        return t

    def bezier(u, c1, c2):
        v = 1 - u
        return 3 * v * u * (v * c1 + u * c2) + u ** 3

    lo, hi = 0.0, 1.0
    for _ in range(16):
        mid = (lo + hi) / 2
        if bezier(mid, x1, x2) < t:
            lo = mid
        else:
            hi = mid
    return bezier((lo + hi) / 2, y1, y2)


class Track:
    def __init__(self, keys):
        self.keys = sorted(keys, key=lambda key: key[0])
        self.frames = [key[0] for key in self.keys]
        if len(set(self.frames)) != len(self.frames):
            raise ValueError('Duplicate VMD bone keyframe')

    def sample(self, frame):
        return self.pose(frame)[0]

    def pose(self, frame):
        index = bisect_left(self.frames, frame)
        if index == len(self.keys):
            return self.keys[-1][1:3]
        end, target, target_position, curve = self.keys[index]
        if frame == end or index == 0:
            return target, target_position
        start, source, source_position, _ = self.keys[index - 1]
        ratio = (frame - start) / (end - start)
        rotation = slerp(source, target, bezier_ratio(ratio, curve, 3))
        if target_position == source_position:
            return rotation, target_position
        position = tuple(a if a == b else a + (b - a) * bezier_ratio(ratio, curve, i)
                         for i, (a, b) in enumerate(zip(source_position, target_position)))
        return rotation, position


def read_vmd(path, arms_only=False):
    data = path.read_bytes()
    if len(data) < 54 or data[:30].rstrip(b'\0') != b'Vocaloid Motion Data 0002':
        raise ValueError('Expected a VMD 0002 file')
    (count,) = struct.unpack_from('<I', data, 50)
    if 54 + count * BONE_KEY.size > len(data):
        raise ValueError('Truncated VMD bone section')

    names = {side + bone for side, _, _ in SIDES for bone in ARM_BONES} if arms_only else FULL_BONES
    keys = {name: [] for name in names}
    records_end = 54 + count * BONE_KEY.size
    last_frame = 0
    for name, frame, x, y, z, qx, qy, qz, qw, curve in BONE_KEY.iter_unpack(memoryview(data)[54:records_end]):
        last_frame = max(last_frame, frame)
        name = decode_name(name)
        if name not in keys:
            continue
        if not arms_only and not all(map(math.isfinite, (x, y, z))):
            raise ValueError(f'Invalid VMD offset for {name} at frame {frame}')
        keys[name].append((frame, unit((qx, qy, qz, qw)), ZERO if arms_only else (x, y, z), curve))
    if arms_only:
        for side, _, _ in SIDES:
            for bone in ('腕', 'ひじ'):
                if not keys[side + bone]:
                    raise ValueError(f'Missing VMD bone track {side + bone}')
    tracks = {name: Track(frames) for name, frames in keys.items() if frames}
    if not tracks:
        raise ValueError('No recognized humanoid VMD bone tracks')
    return tracks, last_frame, {} if arms_only else read_ik_switches(data, records_end)


def decode_name(raw):
    return raw.split(b'\0', 1)[0].decode('cp932', errors='replace').translate(WIDE_ASCII)


def read_ik_switches(data, position):
    # Older writers may end the VMD after any of these optional sections.
    for record_size in (23, 61, 28, 9):  # Morph, camera, light, self-shadow.
        if position == len(data):
            return {}
        if position + 4 > len(data):
            raise ValueError('Truncated VMD section count')
        (count,) = struct.unpack_from('<I', data, position)
        position += 4 + count * record_size
        if position > len(data):
            raise ValueError('Truncated VMD section')
    if position == len(data):
        return {}
    if position + 4 > len(data):
        raise ValueError('Truncated VMD IK frame count')
    (count,) = struct.unpack_from('<I', data, position)
    position += 4
    switches = {}
    for _ in range(count):
        if position + 9 > len(data):
            raise ValueError('Truncated VMD IK frame')
        frame, _, entries = struct.unpack_from('<IBI', data, position)
        position += 9
        end = position + entries * 21
        if end > len(data):
            raise ValueError('Truncated VMD IK switch list')
        for raw_name, enabled in struct.iter_unpack('<20sB', memoryview(data)[position:end]):
            switches.setdefault(decode_name(raw_name), {})[frame] = bool(enabled)
        position = end
    return {name: (sorted(keys), [keys[frame] for frame in sorted(keys)]) for name, keys in switches.items()}


def sample_directions(tracks, frames, rest_angle):
    def get(name, frame):
        track = tracks.get(name)
        return track.sample(frame) if track else IDENTITY

    def direction(rotation, rest):
        x, y, z, _ = multiply(multiply(rotation, rest), inverse(rotation))
        # MMD +X is the model's left and -Z is forward.
        return unit((-x, y, -z))

    results = {}
    for side, title, sign in SIDES:
        upper, lower = [], []
        rest = (sign * math.cos(rest_angle), -math.sin(rest_angle), 0.0, 0.0)
        for frame in frames:
            parent, shoulder, cancel, arm, twist, elbow = (get(side + bone, frame) for bone in ARM_BONES)
            if abs(dot(cancel, IDENTITY)) > 0.999999:
                # Common MMD rigs cancel the shoulder parent's rotation through an append transform.
                cancel = inverse(parent)
            shoulder_rotation = multiply(multiply(parent, shoulder), cancel)
            upper_rotation = multiply(shoulder_rotation, arm)
            lower_rotation = multiply(multiply(upper_rotation, twist), elbow)
            upper.append(direction(upper_rotation, rest))
            lower.append(direction(lower_rotation, rest))
        results[title + 'Upper'] = upper
        results[title + 'Lower'] = lower
    return results


def simplify(vectors, tolerance):
    """Keep enough keys to stay within tolerance at the original 30 fps sample times."""
    final = len(vectors) - 1
    kept = {0, final}
    intervals = [(0, final)]
    while intervals:
        start, end = intervals.pop()
        a, b = vectors[start], vectors[end]
        if dot(a, b) < -0.985:
            if end - start == 1:
                raise ValueError('Direction reverses in one source frame')
            split = (start + end) // 2
        else:
            worst = tolerance
            split = None
            for frame in range(start + 1, end):
                ratio = (frame - start) / (end - start)
                interpolated = unit(tuple(x + (y - x) * ratio for x, y in zip(a, b)))
                similarity = dot(vectors[frame], interpolated)
                if similarity < worst:
                    worst, split = similarity, frame
            if split is None:
                continue
        kept.add(split)
        intervals.extend(((start, split), (split, end)))
    if len(kept) > 600:
        raise ValueError('Too many keys in one track, shorten the segments or increase the tolerance')
    return [[i / FPS, *vectors[i]] for i in sorted(kept)]


def add(a, b):
    return tuple(x + y for x, y in zip(a, b))


def subtract(a, b):
    return tuple(x - y for x, y in zip(a, b))


def scale(v, factor):
    return tuple(x * factor for x in v)


def length(v):
    return math.sqrt(dot(v, v))


def cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def rotate(q, v):
    twice_cross = scale(cross(q, v), 2)
    return add(add(v, scale(twice_cross, q[3])), cross(q, twice_cross))


def from_to(source, target):
    a, b = unit(source), unit(target)
    cosine = dot(a, b)
    if cosine < -0.999999:
        basis = (1, 0, 0) if abs(a[0]) < .8 else (0, 1, 0)
        return (*unit(cross(a, basis)), 0.0)
    return unit((*cross(a, b), 1.0 + cosine))


def compose(parent, child):
    return multiply(parent[0], child[0]), add(parent[1], rotate(parent[0], child[1]))


def project_perpendicular(v, axis):
    return subtract(v, scale(axis, dot(v, axis)))


# Approximate Tda/MMD rest pivots in MMD units. VMD contains no skeleton geometry.
HIP_HEIGHT = 9.65
UPPER_LEG = (0.04, -4.08, -0.27)
LOWER_LEG = (0.08, -4.21, 0.24)
TOE = (0.0, -1.05, -1.12)
FORWARD = (0.0, 0.0, -1.0)


def bake_leg(hip, upper_rest, lower_rest, upper_fk, lower_local, ankle_target, target_rotation):
    """Solve a knee and two model-axis FK rotations from a source ankle goal."""
    first, second = length(upper_rest), length(lower_rest)
    reach = subtract(ankle_target, hip)
    distance = length(reach)
    axis = scale(reach, 1.0 / distance) if distance > 1e-5 else unit(rotate(upper_fk, upper_rest))
    clamped = max(abs(first - second) + 0.001, min(first + second - 0.001, distance))
    ankle = add(hip, scale(axis, clamped))
    pole = project_perpendicular(rotate(upper_fk, FORWARD), axis)
    if length(pole) < 0.01:
        pole = project_perpendicular(rotate(target_rotation, FORWARD), axis)
    if length(pole) < 0.01:
        pole = project_perpendicular(FORWARD if abs(axis[2]) < .8 else (1.0, 0.0, 0.0), axis)

    along = (first * first - second * second + clamped * clamped) / (2.0 * clamped)
    rise = math.sqrt(max(0.0, first * first - along * along))
    knee = add(hip, add(scale(axis, along), scale(unit(pole), rise)))
    upper = multiply(from_to(rotate(upper_fk, upper_rest), subtract(knee, hip)), upper_fk)
    lower_fk = multiply(upper, lower_local)
    lower = multiply(from_to(rotate(lower_fk, lower_rest), subtract(ankle, knee)), lower_fk)
    return upper, lower


def sample_foot_contacts(tracks, switches, start, end):
    def pose(name, frame):
        track = tracks.get(name)
        return track.pose(frame) if track else (IDENTITY, ZERO)

    def fade(value, low, high):
        t = max(0.0, min(1.0, (value - low) / (high - low)))
        return 1.0 - t * t * (3.0 - 2.0 * t)

    rest_y = HIP_HEIGHT + UPPER_LEG[1] + LOWER_LEG[1]
    contacts = []
    for side, _, sign in SIDES:
        name = side + '足IK'
        if name not in tracks:
            raise ValueError('Foot contact inference requires both foot IK tracks')
        ankle = (sign * (0.88 + UPPER_LEG[0] + LOWER_LEG[0]), rest_y, UPPER_LEG[2] + LOWER_LEG[2])
        pivot = (ankle[0], 0.0, ankle[2])
        targets = []
        for frame in range(start, end + 1):
            parent_rotation, parent_offset = pose(side + '足IK親', frame)
            offset = pose(name, frame)[1]
            target = add(add(pivot, parent_offset), rotate(parent_rotation, add(subtract(ankle, pivot), offset)))
            master_rotation, master_offset = pose(ROOT_BONES[0], frame)
            targets.append(add(master_offset, rotate(master_rotation, target)))

        times, values = switches.get(name, ((), ()))
        weights = []
        for index, target in enumerate(targets):
            switch = bisect_right(times, start + index)
            neighbors = targets[max(0, index - 1):index] + targets[index + 1:index + 2]
            speed = max((math.hypot(other[0] - target[0], other[2] - target[2]) * FPS for other in neighbors), default=0)
            weights.append(fade(target[1] - rest_y, 0.25, 0.70) * fade(speed, 2.0, 5.0)
                           if not switch or values[switch - 1] else 0.0)
        contacts.append([min(weight, (weights[max(0, i - 1)] + 2 * weight + weights[min(i + 1, len(weights) - 1)]) / 4)
                         for i, weight in enumerate(weights)])
    return list(zip(*contacts))


def whole_body_pose(tracks, switches, frame, arm_adjustment, foot_ik):
    """Map MMD helper chains into Unity humanoid joints, still in MMD basis here."""
    poses = {}

    def get(*names):
        for name in names:
            if name in tracks:
                return tracks[name].pose(frame)
        return IDENTITY, ZERO

    def enabled(name):
        if not foot_ik or name not in tracks:
            return False
        frames, values = switches.get(name, ((), ()))
        index = bisect_right(frames, frame)
        return values[index - 1] if index else True

    master = get(ROOT_BONES[0])
    body = compose(compose(get(ROOT_BONES[1]), get(ROOT_BONES[2])), get(ROOT_BONES[3]))
    down, up = get('下半身'), get('上半身')
    hips = compose(body, down)
    hip_rest = (0.0, HIP_HEIGHT, 0.0)
    hip_world = add(master[1], rotate(master[0], add(hip_rest, hips[1])))
    hip_rotation = multiply(master[0], hips[0])
    if any(name in tracks for name in (*ROOT_BONES, '下半身')):
        poses['Hips'] = hip_rotation, subtract(hip_world, hip_rest)
    if '上半身' in tracks or '下半身' in tracks:
        # Source upper and lower bodies are siblings, whereas Unity Spine inherits Hips.
        poses['Spine'] = compose((inverse(down[0]), rotate(inverse(down[0]), scale(down[1], -1))), up)
    for source, target in (('上半身2', 'Chest'), ('上半身3', 'UpperChest'), ('首', 'Neck'), ('頭', 'Head')):
        if source in tracks:
            poses[target] = get(source)

    for side, title, sign in SIDES:
        def part(*names):
            return get(*(side + name for name in names))

        def has(*names):
            return any(side + name in tracks for name in names)

        title = title.capitalize()
        shoulder_parent = part('肩P')
        shoulder = part('肩')
        cancel = part('肩C')
        if abs(cancel[0][3]) > 0.999999:
            cancel = inverse(shoulder_parent[0]), cancel[1]
        if has('肩P', '肩'):
            poses[title + 'Shoulder'] = compose(shoulder_parent, shoulder)

        correction = (0.0, 0.0, math.sin(-sign * arm_adjustment / 2), math.cos(arm_adjustment / 2))
        inverse_correction = inverse(correction)

        def adjusted_arm(pose):
            q, p = pose
            return multiply(multiply(inverse_correction, q), correction), rotate(inverse_correction, p)

        if has('腕', '肩C', '肩P', '腕捩', 'ひじ', '手首'):
            arm = compose(compose(cancel, part('腕')), part('腕捩'))
            poses[title + 'UpperArm'] = multiply(arm[0], correction), arm[1]
        if has('ひじ', '手捩'):
            poses[title + 'LowerArm'] = adjusted_arm(compose(part('ひじ'), part('手捩')))
        if has('手首'):
            poses[title + 'Hand'] = adjusted_arm(part('手首'))
        for source, finger, first in FINGERS:
            if finger == 'Thumb' and not has('親指0') and has('親指3'):
                first = 1
            for index, joint in enumerate(FINGER_JOINTS, first):
                name = source + str(index)
                if has(name):
                    poses[title + finger + joint] = adjusted_arm(part(name))
        if has('目') or '両目' in tracks:
            poses[title + 'Eye'] = compose(get('両目'), part('目'))

        upper = part('足', '足D')
        lower = part('ひざ', 'ひざD')
        foot = part('足首', '足首D')
        toe = part('足先EX', 'つま先')
        use_ik = enabled(side + '足IK')
        if use_ik:
            leg_pivot = (sign * 0.88, HIP_HEIGHT, 0.0)
            upper_rest = (sign * UPPER_LEG[0], *UPPER_LEG[1:])
            lower_rest = (sign * LOWER_LEG[0], *LOWER_LEG[1:])
            rest_ankle = add(add(leg_pivot, upper_rest), lower_rest)
            # Common MMD IK parent sits on the ground under the ankle and inherits the master.
            rest_parent = (rest_ankle[0], 0.0, rest_ankle[2])
            parent = part('足IK親')
            goal = part('足IK')
            target = add(add(rest_parent, parent[1]), rotate(parent[0], add(subtract(rest_ankle, rest_parent), goal[1])))
            target = add(master[1], rotate(master[0], target))
            target_rotation = multiply(master[0], multiply(parent[0], goal[0]))
            hip = add(hip_world, rotate(hip_rotation, add(subtract(leg_pivot, hip_rest), upper[1])))
            upper_world, lower_world = bake_leg(hip, upper_rest, lower_rest,
                                               multiply(hip_rotation, upper[0]), lower[0], target, target_rotation)
            upper = multiply(inverse(hip_rotation), upper_world), upper[1]
            lower = multiply(inverse(upper_world), lower_world), lower[1]
            foot = multiply(inverse(lower_world), target_rotation), foot[1]
            if enabled(side + 'つま先IK'):
                target_toe = add(TOE, part('つま先IK')[1])
                if length(target_toe) > 1e-5:
                    toe = multiply(from_to(TOE, target_toe), toe[0]), toe[1]
        for target, value, source in (('UpperLeg', upper, ('足', '足D')), ('LowerLeg', lower, ('ひざ', 'ひざD')),
                                      ('Foot', foot, ('足首', '足首D')), ('Toes', toe, ('足先EX', 'つま先'))):
            if use_ik or has(*source) or has('足IK'):
                poses[title + target] = value
    return poses


def simplify_channel(samples, precision, rotation):
    """Greedily split the worst intervals until within tolerance or at the key cap."""
    if rotation:
        minimum_similarity = math.cos(math.radians(precision) / 2)

        def error(a, b, sample, ratio):
            return minimum_similarity - abs(dot(slerp(a, b, ratio), sample))
    else:
        tolerance_squared = precision * precision

        def error(a, b, sample, ratio):
            difference = tuple(x + (y - x) * ratio - actual for x, y, actual in zip(a, b, sample))
            return dot(difference, difference) - tolerance_squared

    heap = []

    def measure(start, end):
        worst, split = 0.0, None
        a, b = samples[start], samples[end]
        for frame in range(start + 1, end):
            delta = error(a, b, samples[frame], (frame - start) / (end - start))
            if delta > worst:
                worst, split = delta, frame
        if split is not None:
            heapq.heappush(heap, (-worst, start, split, end))

    last = len(samples) - 1
    kept = {0, last}
    measure(0, last)
    while heap and len(kept) < MAX_KEYS:
        _, start, split, end = heapq.heappop(heap)
        kept.add(split)
        measure(start, split)
        measure(split, end)

    keys = []
    previous = None
    for index in sorted(kept):
        values = samples[index]
        if rotation and previous is not None and dot(values, previous) < 0:
            values = scale(values, -1)
        previous = values
        keys.append([index / FPS, *values])
    return keys, bool(heap)


def whole_body_channels(tracks, switches, frames, args, hip_origin):
    rotations, offsets = {}, {}
    clipped_offsets = set()
    arm_adjustment = math.radians(args.rest_angle - args.target_rest_angle)
    for frame in frames:
        pose = whole_body_pose(tracks, switches, frame, arm_adjustment, not args.no_foot_ik)
        for bone, (q, p) in pose.items():
            if bone == 'Hips':
                p = (0.0, p[1], 0.0) if args.in_place else subtract(p, hip_origin)
            # The sign change is a half-turn about Y, for both translations and quaternions.
            rotations.setdefault(bone, []).append(unit((-q[0], q[1], -q[2], q[3])))
            offset = scale((-p[0], p[1], -p[2]), args.unit_scale)
            if any(abs(component) > MAX_OFFSET for component in offset):
                clipped_offsets.add(bone)
                offset = tuple(max(-MAX_OFFSET, min(MAX_OFFSET, component)) for component in offset)
            offsets.setdefault(bone, []).append(offset)

    channels, capped = {}, 0
    for bone, samples in rotations.items():
        rotation, capped_rotation = simplify_channel(samples, args.rotation_error, rotation=True)
        channel = {'rotation': rotation}
        capped += int(capped_rotation)
        position = offsets[bone]
        if any(dot(v, v) > 1e-10 for v in position):
            channel['offset'], capped_offset = simplify_channel(position, args.offset_error, rotation=False)
            capped += int(capped_offset)
        channels['human:' + bone] = channel
    return channels, capped, sorted(clipped_offsets)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('input', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--id', required=True)
    parser.add_argument('--label')
    parser.add_argument('--base', type=Path, help='Append to an existing catalog, replacing any matching IDs')
    parser.add_argument('--segment-seconds', type=int, default=27)
    parser.add_argument('--start-frame', type=int, default=0)
    parser.add_argument('--end-frame', type=int)
    parser.add_argument('--rest-angle', type=float, default=36.0, help='MMD rest arm angle below horizontal')
    parser.add_argument('--arms-only', action='store_true', help='Export legacy schema 1 arm directions')
    parser.add_argument('--max-error', type=float, default=8.0, help='Legacy directional simplification error in degrees')
    parser.add_argument('--target-rest-angle', type=float, default=0.0,
                        help='Target bind arm angle below horizontal (0 for a T-pose)')
    parser.add_argument('--rotation-error', type=float, default=1.2, help='Rotation simplification error in degrees')
    parser.add_argument('--offset-error', type=float, default=0.003, help='Offset simplification error in Unity units')
    parser.add_argument('--unit-scale', type=float, default=0.08, help='Unity units per MMD unit')
    parser.add_argument('--no-foot-ik', action='store_true', help='Keep source leg FK and skip offline IK baking')
    parser.add_argument('--in-place', action='store_true', help='Keep vertical hip motion and remove horizontal travel')
    parser.add_argument('--keep-hands-outside-torso', action='store_true', help='Enable the game-side wrist clearance correction')
    parser.add_argument('--retarget-arm-directions', action='store_true', help='Bake chest-relative arm aiming for generic target rigs')
    parser.add_argument('--ground-feet', action='store_true', help='Infer foot contact weights from the source ankle IK goals')
    args = parser.parse_args()
    if args.arms_only and (args.keep_hands_outside_torso or args.retarget_arm_directions or args.ground_feet):
        parser.error('Torso clearance, chest-relative arm aiming and foot grounding require full-body export')
    if args.ground_feet and args.no_foot_ik:
        parser.error('Foot grounding needs source ankle IK goals')
    if not re.fullmatch(r'[a-z0-9_-]{1,29}', args.id):
        parser.error('ID must contain 1–29 lowercase letters, digits, underscores or hyphens')
    if not 1 <= args.segment_seconds <= 30 or not 0 <= args.rest_angle <= 75 or not 0 < args.max_error <= 25:
        parser.error('Invalid segment length, rest angle or max error')
    if not (0 <= args.target_rest_angle <= 75 and 0 < args.rotation_error <= 25
            and 0 < args.offset_error <= 1 and 0 < args.unit_scale <= 1):
        parser.error('Invalid target rest angle, rotation/offset error or unit scale')

    try:
        tracks, last_frame, switches = read_vmd(args.input, args.arms_only)
        end = last_frame if args.end_frame is None else args.end_frame
        if not 0 <= args.start_frame <= end - 6 <= last_frame - 6:
            raise ValueError('Invalid clip range or duration below 0.2 s')
        length = end - args.start_frame
        segment_limit = args.segment_seconds * FPS
        count = math.ceil(length / segment_limit)
        if count > 32:
            raise ValueError('Action catalog supports at most 32 segments')
        schema = 1 if args.arms_only else 2
        catalog = json.loads(args.base.read_text(encoding='utf-8-sig')) if args.base else {'schema': schema, 'actions': []}
        if catalog['schema'] not in (1, schema) or not isinstance(catalog['actions'], list):
            raise ValueError(f'Expected a compatible schema {schema} base action catalog')
        catalog['schema'] = schema
        origin = ZERO
        if not args.arms_only:
            angle = math.radians(args.rest_angle - args.target_rest_angle)
            initial_pose = whole_body_pose(tracks, switches, args.start_frame, angle, not args.no_foot_ik)
            start_x, _, start_z = initial_pose.get('Hips', (IDENTITY, ZERO))[1]
            origin = start_x, 0.0, start_z
            sequences = catalog.setdefault('sequences', [])
            replaced = {args.id, *(f'{args.id}_{i + 1:02d}' for i in range(count))}
            for sequence in sequences:
                if sequence['id'] == args.id:
                    replaced.update(sequence['parts'])
                elif replaced.intersection(sequence['parts']):
                    raise ValueError('A segment ID already belongs to another sequence')
            catalog['actions'] = [clip for clip in catalog['actions'] if clip['id'] not in replaced]
            sequences[:] = [sequence for sequence in sequences if sequence['id'] != args.id]
            if count > 1:
                sequence = {'id': args.id, 'parts': [f'{args.id}_{i + 1:02d}' for i in range(count)]}
                if args.label:
                    sequence['label'] = args.label
                sequences.append(sequence)

        contacts = sample_foot_contacts(tracks, switches, args.start_frame, end) if args.ground_feet else None
        tolerance = math.cos(math.radians(args.max_error))
        for i in range(count):
            start = args.start_frame + round(i * length / count)
            stop = args.start_frame + round((i + 1) * length / count)
            duration = (stop - start) / FPS
            action_id = args.id if count == 1 else f'{args.id}_{i + 1:02d}'
            action = {'id': action_id, 'duration': duration, 'fade': min(0.18, duration / 2)}
            if args.keep_hands_outside_torso:
                action['keepHandsOutsideTorso'] = True
            if args.label:
                label = args.label if count == 1 else f'{args.label} {i + 1:02d}'
                if len(label.encode('utf-16-le')) // 2 > 32 or re.search(r'[<>\x00-\x1f\x7f-\x9f]', label):
                    raise ValueError('Invalid or too long action label')
                action['label'] = label
            frames = range(start, stop + 1)
            capped = 0
            clipped = []
            if args.arms_only:
                directions = sample_directions(tracks, frames, math.radians(args.rest_angle))
                action['tracks'] = {bone: simplify(vectors, tolerance) for bone, vectors in directions.items()}
                key_count = sum(map(len, action['tracks'].values()))
            else:
                action['bones'], capped, clipped = whole_body_channels(tracks, switches, frames, args, origin)
                if not action['bones']:
                    raise ValueError('VMD tracks did not produce any mapped humanoid bones')
                key_count = sum(len(keys) for bone in action['bones'].values() for keys in bone.values())
                if args.retarget_arm_directions:
                    for side, _, _ in SIDES:
                        if not all(side + bone in tracks for bone in ('腕', 'ひじ')):
                            raise ValueError('Chest-relative arm aiming needs both upper-arm and forearm tracks')
                    directions = sample_directions(tracks, frames, math.radians(args.rest_angle))
                    action['armDirections'] = {bone: simplify(vectors, tolerance) for bone, vectors in directions.items()}
                    key_count += sum(map(len, action['armDirections'].values()))
                if contacts is not None:
                    action['footContacts'] = [[(frame - start) / FPS,
                                               *contacts[frame - args.start_frame]]
                                              for frame in frames]
                    key_count += len(action['footContacts'])
            catalog['actions'] = [clip for clip in catalog['actions'] if clip['id'] != action_id]
            catalog['actions'].append(action)
            cap_details = f', {capped} channels reached the {MAX_KEYS}-key cap before tolerance' if capped else ''
            clip_details = f', offset clipped to ±{MAX_OFFSET:g} on {", ".join(clipped)}' if clipped else ''
            print(f'{action_id}: {(start / FPS):.2f}–{(stop / FPS):.2f}s, {key_count} keys{cap_details}{clip_details}')
        payload = encode_catalog(catalog)
        limit = 256 * 1024 if args.arms_only else 8 * 1024 * 1024
        if len(payload) > limit or len(catalog['actions']) + len(catalog.get('sequences', [])) > 32:
            raise ValueError(f'Catalog exceeds the {limit // 1024} KiB / 32 action limit')
        args.output.write_bytes(payload)
        print(f'{len(catalog["actions"])} actions, {len(payload)} bytes')
    except (OSError, ValueError, KeyError, TypeError) as exc:
        parser.exit(1, f'{exc}\n')


if __name__ == '__main__':
    main()
