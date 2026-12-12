"""Deterministic, API-only vegetation for the frozen ReferenceCity layout.

Coordinates passed to the API are metres; layout and tree heights come from
spec's millimetres. No Blender dependency or import-time scene mutations.
Each canopy has 180 small broken sprays following outstretched branches,
with 5400 curled petal/leaf blades and 6480 tiny tufts batched by material.
No large ellipsoids are used for the crown.
"""
import math
import random

try:
    from . import spec
except ImportError:  # Also supports loading the builders from their directory.
    import spec


class _Batch:
    """A collection of closed, outward-wound shells sharing one material."""

    def __init__(self):
        self.verts = []
        self.faces = []

    def add(self, verts, faces):
        offset = len(self.verts)
        self.verts.extend(verts)
        self.faces.extend(tuple(offset + i for i in face) for face in faces)

    def emit(self, api, name, mat):
        if self.faces:
            api.mesh(name, self.verts, self.faces, mat)


def _add(a, b):
    return tuple(x + y for x, y in zip(a, b))


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0])


def _unit(v):
    length = math.sqrt(sum(x * x for x in v))
    return tuple(x / length for x in v)


def _tube(batch, points, radii, sides=8):
    """Tapered bent limb, with local perpendicular rings and closed caps."""
    verts = []
    for j, (p, radius) in enumerate(zip(points, radii)):
        before = points[max(0, j - 1)]
        after = points[min(len(points) - 1, j + 1)]
        direction = _unit(tuple(b - a for a, b in zip(before, after)))
        ref = (0, 0, 1) if abs(direction[2]) < 0.94 else (1, 0, 0)
        u = _unit(_cross(ref, direction))
        v = _cross(direction, u)
        for i in range(sides):
            angle = math.tau * i / sides
            verts.append(tuple(p[k] + radius * (math.cos(angle) * u[k]
                                                + math.sin(angle) * v[k])
                               for k in range(3)))
    faces = [tuple(reversed(range(sides)))]
    for j in range(len(points) - 1):
        for i in range(sides):
            a = j * sides + i
            b = j * sides + (i + 1) % sides
            faces.append((a, b, b + sides, a + sides))
    faces.append(tuple((len(points) - 1) * sides + i for i in range(sides)))
    batch.add(verts, faces)


def _blade(batch, center, length, width, phase, tilt, rng):
    """A curled, asymmetric six-sided petal/leaf with a very thin back.

    Twelve triangles make a closed blade, rather than a faceted crown ball.
    The curved midrib and scalloped edge make broken silhouettes at all angles.
    """
    u = (math.cos(phase) * math.cos(tilt),
         math.sin(phase) * math.cos(tilt), math.sin(tilt))
    v = (-math.sin(phase), math.cos(phase), 0)
    n = _cross(u, v)
    outline = ((-0.90, 0.0), (-0.36, -0.82), (0.45, -0.70),
               (1.0, 0.08), (0.25, 0.92), (-0.50, 0.61))
    verts = []
    for along, across in outline:
        along *= length * rng.uniform(0.86, 1.12)
        across *= width * rng.uniform(0.82, 1.12)
        curl = length * (0.13 * (along / length) ** 2 - 0.035)
        verts.append(tuple(center[k] + u[k] * along + v[k] * across
                           + n[k] * curl for k in range(3)))
    for thickness in (length * 0.045, -length * 0.010):
        verts.append(tuple(center[k] + n[k] * thickness for k in range(3)))
    faces = []
    for i in range(6):
        faces.extend(((i, (i + 1) % 6, 6), ((i + 1) % 6, i, 7)))
    batch.add(verts, faces)


def _spray(crowns, detail, center, direction, height, cherry, rng):
    """Dense volume of 30 overlapping blades and 36 small flower/leaf tufts.

    Six times the former geometry density, spread THROUGH an irregular
    branch-aligned volume, never on the surface of a ball. Neighbouring
    sprays overlap to bury twigs in foliage. Typical mature sprays span
    about two metres, including the curled blade tips.
    """
    weights = (3, 7, 3, 1) if cherry else (3, 5, 3, 2)
    # Keep small trees lush too: use a 0.85--1.05 m spread at all heights.
    spread = min(1.05, max(0.85, height * 0.095))
    c, s = math.cos(direction), math.sin(direction)

    def inside_volume(index, count):
        # Stratified along the twig, jittered across its entire volume.
        # Three lobed fingers break the edge without hollow spherical shells.
        along = ((index + rng.random()) / count * 2 - 1) * spread * 0.83
        across = rng.uniform(-1, 1) * spread * (0.67 + 0.18 * math.sin(index * 1.73))
        vertical = rng.uniform(-0.57, 0.63) * spread
        along += math.sin(index * 2.39996323) * spread * 0.14
        return (center[0] + c * along - s * across,
                center[1] + s * along + c * across,
                center[2] + vertical)

    for j in range(30):
        angle = direction + rng.uniform(-math.pi, math.pi)
        p = inside_volume(j, 30)
        # Larger overlapping interior blades provide the floral mass; tiny
        # tufts below add a finer edge. No opaque core mesh is introduced.
        size = min(0.43, max(0.24, height * rng.uniform(0.027, 0.043)))
        tone = rng.choices(range(4), weights=weights)[0]
        _blade(crowns[tone], p, size, size * rng.uniform(0.61, 0.92),
               angle, rng.uniform(-1.25, 1.25), rng)
    for j in range(36):
        angle = direction + j * 2.399963229728653
        p = inside_volume(j, 36)
        size = height * rng.uniform(0.005, 0.011)
        tone = rng.choices(range(4), weights=weights)[0]
        _octa(detail[tone], p, (size, size * 0.75, size * 0.38), angle)


def _octa(batch, center, axes, phase=0):
    """Eight triangular faces, six vertices; a tiny angular floral tuft."""
    c, s = math.cos(phase), math.sin(phase)
    x, y, z = axes
    offsets = ((x * c, x * s, 0), (-y * s, y * c, 0),
               (-x * c, -x * s, 0), (y * s, -y * c, 0),
               (0, 0, z), (0, 0, -z))
    faces = []
    for i in range(4):
        faces.extend(((i, (i + 1) % 4, 4), ((i + 1) % 4, i, 5)))
    batch.add([_add(center, p) for p in offsets], faces)


def _tree(api, label, position_mm, cherry, mats, seed):
    rng = random.Random(seed)
    x, y, height = (n / 1000.0 for n in position_mm)
    origin = (x, y, 0.10)
    # A slight lean, flared root foot, and three imperfect trunk segments.
    lean = (rng.uniform(-0.025, 0.025) * height,
            rng.uniform(-0.025, 0.025) * height)
    def local(dx, dy, dz):
        return (x + dx, y + dy, origin[2] + dz)
    wood, roots = _Batch(), _Batch()
    trunk = [origin, local(lean[0] * 0.25, lean[1] * 0.25, height * 0.17),
             local(lean[0] * 0.8, lean[1] * 0.8, height * 0.30),
             local(lean[0], lean[1], height * 0.43)]
    _tube(wood, trunk, [height * r for r in (0.033, 0.024, 0.019, 0.011)], 10)
    rotation = rng.uniform(0, math.tau)
    for i in range(6):
        angle = rotation + i * math.tau / 6
        foot = local(math.cos(angle) * height * 0.065,
                     math.sin(angle) * height * 0.065, 0.015)
        _tube(roots, [foot, local(0, 0, height * 0.10)],
              [height * 0.008, height * 0.020], 6)
    crowns = [_Batch() for _ in range(4)]
    detail = [_Batch() for _ in range(4)]
    # Nine unevenly ascending scaffold limbs spread sideways. Their tips
    # are NOT arranged in horizontal tiers or a stack of canopy ellipsoids.
    # Heights retain spec's intended skyline; lower limbs are much longer.
    levels = (0.57, 0.70, 0.63, 0.85, 0.68, 0.78, 0.59, 0.91, 0.74)
    for i, level in enumerate(levels):
        angle = rotation + i * 2.399963229728653 + rng.uniform(-0.19, 0.19)
        reach = height * (0.53 - level * 0.19) * rng.uniform(0.88, 1.12)
        start = trunk[2] if i % 3 == 0 else trunk[3]
        middle = local(lean[0] + math.cos(angle) * reach * 0.47,
                       lean[1] + math.sin(angle) * reach * 0.47,
                       height * (level - 0.13))
        end = local(lean[0] + math.cos(angle) * reach,
                    lean[1] + math.sin(angle) * reach * 0.88,
                    height * level)
        _tube(wood, [start, middle, end],
              [height * 0.015, height * 0.009, height * 0.0035], 8)
        # Four secondary forks per scaffold limb, five dense sprays per fork.
        # Overlapping volumetric sprays bury the scaffold in floral foliage.
        for fork in range(4):
            t = 0.34 + fork * 0.19
            base = tuple(middle[k] * (1 - t) + end[k] * t for k in range(3))
            side = -1 if fork % 2 else 1
            heading = angle + side * rng.uniform(0.52, 1.03)
            length = height * rng.uniform(0.095, 0.18)
            tip = (base[0] + math.cos(heading) * length,
                   base[1] + math.sin(heading) * length,
                   base[2] + height * rng.uniform(0.015, 0.065))
            elbow = tuple(base[k] * 0.48 + tip[k] * 0.52 for k in range(3))
            elbow = (elbow[0], elbow[1], elbow[2] + height * 0.012)
            _tube(wood, [base, elbow, tip],
                  [height * 0.0034, height * 0.0020, height * 0.0006], 6)
            for j in range(5):
                u = 0.20 + j * 0.19
                center = tuple(base[k] * (1 - u) + tip[k] * u for k in range(3))
                lateral = side * height * rng.uniform(0.015, 0.043)
                center = (center[0] - math.sin(heading) * lateral,
                          center[1] + math.cos(heading) * lateral,
                          center[2] + height * rng.uniform(-0.018, 0.025))
                twig_base = tuple(base[k] * (1 - u * 0.83) + tip[k] * u * 0.83
                                  for k in range(3))
                _tube(wood, [twig_base, center],
                      [height * 0.0011, height * 0.00035], 5)
                _spray(crowns, detail, center, heading, height, cherry, rng)
    wood.emit(api, label + '_BranchingTrunk', mats['bark'])
    roots.emit(api, label + '_RootFlare', mats['root'])
    palette = mats['pink'] if cherry else mats['green']
    for i, mat in enumerate(palette):
        crowns[i].emit(api, label + '_Crown_%d' % i, mat)
        detail[i].emit(api, label + '_SurfaceTufts_%d' % i, mat)


def _planter(api, x, number, mats):
    label = 'VEG_FlowerBox_%02d' % number
    y, bottom, width, depth, height = -16.0, 0.10, 3.3, 0.88, 0.68
    # An actual open long terracotta box: floor and four walls, dark soil
    # recessed beneath a contrasting thick rim.
    api.box(label + '_Floor', (x, y, bottom + 0.07), (width, depth, 0.14), mats['terra'])
    for sign in (-1, 1):
        api.box(label + '_LongWall_%s' % sign,
                (x, y + sign * (depth / 2 - 0.055), bottom + height / 2),
                (width, 0.11, height), mats['terra'])
        api.box(label + '_EndWall_%s' % sign,
                (x + sign * (width / 2 - 0.055), y, bottom + height / 2),
                (0.11, depth - 0.22, height), mats['terra'])
        api.box(label + '_LongRim_%s' % sign,
                (x, y + sign * (depth / 2 - 0.055), bottom + height),
                (width + 0.07, 0.15, 0.10), mats['rim'])
        api.box(label + '_EndRim_%s' % sign,
                (x + sign * (width / 2 - 0.055), y, bottom + height),
                (0.15, depth - 0.16, 0.10), mats['rim'])
    soil_z = bottom + height - 0.09
    api.box(label + '_Soil', (x, y, soil_z - 0.06),
            (width - 0.22, depth - 0.22, 0.12), mats['soil'])
    rng = random.Random(911 + number)
    leaves, stems = _Batch(), _Batch()
    petals = [_Batch() for _ in range(3)]
    hearts = _Batch()
    # Staggered dense planting, with actual five-petal little flowers.
    for row in range(5):
        for col in range(22):
            px = x - 1.43 + col * 0.135 + rng.uniform(-0.035, 0.035)
            py = y - 0.27 + row * 0.135 + rng.uniform(-0.025, 0.025)
            z = soil_z + rng.uniform(0.13, 0.34)
            stem_tip = (px, py, z)
            _tube(stems, [(px - 0.025, py, soil_z), stem_tip], (0.009, 0.005), 4)
            for side in (-1, 1):
                _octa(leaves, (px + side * 0.045, py, z - 0.07),
                      (0.072, 0.027, 0.019), rng.uniform(0, math.tau))
            color = rng.choices(range(3), weights=(5, 4, 3))[0]
            size = rng.uniform(0.038, 0.058)
            for petal in range(5):
                angle = math.tau * petal / 5 + row * 0.4
                p = (px + math.cos(angle) * size * 0.73,
                     py + math.sin(angle) * size * 0.73, z)
                _octa(petals[color], p, (size * 0.75, size * 0.53, size * 0.28), angle)
            _octa(hearts, (px, py, z + 0.012), (0.018, 0.018, 0.015))
    leaves.emit(api, label + '_DenseLeaves', mats['green'][1])
    stems.emit(api, label + '_Stems', mats['green'][2])
    hearts.emit(api, label + '_FlowerHearts', mats['flower_yellow'])
    for batch, color, mat in zip(petals, ('White', 'Pink', 'Yellow'),
                                 (mats['flower_white'], mats['pink'][0], mats['flower_yellow'])):
        batch.emit(api, label + '_' + color + 'Petals', mat)


def build(api):
    """Build every frozen tree and three street flower boxes using only api.

    The passed API supplies box/sphere/beam/mesh/material. Only box, mesh and
    material are needed: batched meshes keep this module under 200 objects.
    Local RNGs make repeated builds deterministic without changing global RNG.
    Returns the layout counts for the caller's build log.
    """
    def material(name, rgb):
        return api.material('VEG_' + name, rgb)
    mats = {
        'bark': material('WarmBark', (0.24, 0.115, 0.075)),
        'root': material('RootBark', (0.19, 0.085, 0.052)),
        'pink': [material('BlossomPale', (0.95, 0.49, 0.65)),
                 material('BlossomPink', (0.89, 0.29, 0.48)),
                 material('BlossomDeep', (0.65, 0.13, 0.31)),
                 material('BlossomLight', (1.0, 0.66, 0.76))],
        'green': [material('LeafSun', (0.43, 0.66, 0.14)),
                  material('LeafMid', (0.20, 0.43, 0.085)),
                  material('LeafShade', (0.075, 0.27, 0.055)),
                  material('LeafLime', (0.59, 0.74, 0.23))],
        'terra': material('Terracotta', (0.58, 0.25, 0.15)),
        'rim': material('TerracottaRim', (0.76, 0.39, 0.24)),
        'soil': material('PottingSoil', (0.105, 0.065, 0.035)),
        'flower_white': material('FlowerIvory', (1.0, 0.96, 0.83)),
        'flower_yellow': material('FlowerGold', (1.0, 0.72, 0.13)),
    }
    for i, position in enumerate(spec.SAKURA_MM):
        _tree(api, 'VEG_Sakura_%02d' % (i + 1), position, True, mats, 1450 + i)
    for i, position in enumerate(spec.GREEN_MM):
        _tree(api, 'VEG_Green_%02d' % (i + 1), position, False, mats, 2800 + i)
    for i, x in enumerate((-20.0, -7.0, 4.0)):
        _planter(api, x, i + 1, mats)
    return {'sakura': len(spec.SAKURA_MM), 'green': len(spec.GREEN_MM),
            'flower_boxes': 3, 'canopy_clusters_per_tree': 180,
            'curled_blades_per_tree': 5400, 'surface_tufts_per_tree': 6480}
