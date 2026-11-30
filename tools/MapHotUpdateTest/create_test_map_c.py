import bpy
import json
import math
import os
from mathutils import Vector

OUT_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", "artifacts", "map-hot-update-test"))
os.makedirs(OUT_DIR, exist_ok=True)
BLEND_PATH = os.path.join(OUT_DIR, "TestMap_C_migrated.blend")
STAGED_BLEND_PATH = os.path.join(OUT_DIR, "TestMap_C_staged.blend")
MANIFEST_PATH = os.path.join(OUT_DIR, "TestMap_C.manifest.json")

# Reset scene
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.unit_settings.system = 'METRIC'
scene.unit_settings.scale_length = 1.0
scene['map_id'] = 'test_map_c'
scene['map_version'] = 'C.001'
scene['terrain_load_policy'] = 'disabled_at_startup'
scene['npc_policy'] = 'preserve_and_relocate'
scene['test_purpose'] = 'hot_update_map_without_initial_terrain_load'

# Collections
root = bpy.data.collections.new('HOT_UPDATE_TEST')
scene.collection.children.link(root)
collections = {}
for name in ['MAP_A_TERRAIN_DISABLED', 'MAP_C_TERRAIN', 'MAP_C_STRUCTURES', 'NPC_RUNTIME', 'NPC_TARGETS_MAP_C', 'ANNOTATIONS']:
    col = bpy.data.collections.new(name)
    root.children.link(col)
    collections[name] = col
collections['MAP_A_TERRAIN_DISABLED'].hide_viewport = True
collections['MAP_A_TERRAIN_DISABLED'].hide_render = True
collections['MAP_A_TERRAIN_DISABLED']['load_policy'] = 'forbidden_at_startup'
collections['MAP_C_TERRAIN']['load_policy'] = 'load_after_update_ready'
collections['NPC_RUNTIME']['load_policy'] = 'always_loaded'

# Materials
def mat(name, color, metallic=0.0, roughness=0.7):
    m = bpy.data.materials.new(name)
    m.diffuse_color = (*color, 1.0)
    m.use_nodes = True
    bsdf = m.node_tree.nodes.get('Principled BSDF')
    if bsdf:
        bsdf.inputs['Base Color'].default_value = (*color, 1.0)
        bsdf.inputs['Metallic'].default_value = metallic
        bsdf.inputs['Roughness'].default_value = roughness
    return m
m_ground = mat('MapC_Ground', (0.16, 0.34, 0.18))
m_road = mat('MapC_Road', (0.12, 0.13, 0.15))
m_water = mat('MapC_Water', (0.05, 0.25, 0.55), metallic=0.1, roughness=0.25)
m_building = mat('MapC_Building', (0.48, 0.30, 0.16))
m_roof = mat('MapC_Roof', (0.35, 0.07, 0.05))
m_old = mat('OldTerrain_Disabled', (0.35, 0.08, 0.08))
m_npc = mat('NPC_Runtime', (0.08, 0.42, 0.95), metallic=0.05, roughness=0.45)
m_target = mat('NPC_Target', (1.0, 0.65, 0.04), metallic=0.0, roughness=0.35)
m_text = mat('Annotation', (0.95, 0.95, 0.95), roughness=0.5)

# Helpers
def move_to(obj, collection):
    for c in list(obj.users_collection):
        c.objects.unlink(obj)
    collection.objects.link(obj)

def cube(name, loc, scale, material, collection, bevel=0.0):
    bpy.ops.mesh.primitive_cube_add(location=loc)
    o = bpy.context.object
    o.name = name
    o.scale = (scale[0] / 2, scale[1] / 2, scale[2] / 2)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    if material:
        o.data.materials.append(material)
    move_to(o, collection)
    if bevel:
        mod = o.modifiers.new('SoftEdges', 'BEVEL')
        mod.width = bevel
        mod.segments = 2
    return o

def cyl(name, loc, radius, depth, material, collection):
    bpy.ops.mesh.primitive_cylinder_add(vertices=16, radius=radius, depth=depth, location=loc)
    o = bpy.context.object
    o.name = name
    if material:
        o.data.materials.append(material)
    move_to(o, collection)
    return o

def empty(name, loc, collection, color=(1, 0.5, 0, 1)):
    o = bpy.data.objects.new(name, None)
    o.empty_display_type = 'SPHERE'
    o.empty_display_size = 1.2
    o.color = color
    o.location = loc
    collection.objects.link(o)
    return o

def text(name, body, loc, size, collection, color_mat):
    cu = bpy.data.curves.new(name + '_Curve', 'FONT')
    cu.body = body
    cu.align_x = 'CENTER'
    cu.size = size
    cu.extrude = 0.015
    o = bpy.data.objects.new(name, cu)
    collection.objects.link(o)
    o.location = loc
    o.rotation_euler = (math.radians(72), 0, 0)
    cu.materials.append(color_mat)
    return o

# Disabled old terrain: a red wire-like slab retained only as metadata evidence.
old = cube('OLD_TERRAIN_DO_NOT_LOAD', (0, 0, -0.75), (30, 24, 1.0), m_old, collections['MAP_A_TERRAIN_DISABLED'])
old['map_id'] = 'test_map_a'
old['map_version'] = 'A.099'
old['load_policy'] = 'forbidden_at_startup'
old['reason'] = 'negative control: must remain unloaded during initial game start'

# Map C terrain, 30m x 24m, with separated tiles to make replacement visible.
ground = cube('MAP_C_TERRAIN_ROOT', (0, 0, -0.5), (30, 24, 1.0), m_ground, collections['MAP_C_TERRAIN'])
ground['map_id'] = 'test_map_c'
ground['map_version'] = 'C.001'
ground['resource_role'] = 'terrain'
ground['load_policy'] = 'load_after_update_ready'
# Roads and water landmarks
cube('MAP_C_ROAD_MAIN', (0, 0, 0.03), (4.0, 24, 0.08), m_road, collections['MAP_C_TERRAIN'])
cube('MAP_C_ROAD_CROSS', (0, 0, 0.04), (30, 3.2, 0.08), m_road, collections['MAP_C_TERRAIN'])
cube('MAP_C_WATER', (-9.5, 7.0, 0.08), (6.0, 7.0, 0.12), m_water, collections['MAP_C_TERRAIN'])

# Structures create stable anchors for NPC relocation.
structures = [
    ('MAP_C_GATE_NORTH', (0, 9.5, 1.5), (6, 2, 3), m_building),
    ('MAP_C_TOWER_EAST', (10, 4.8, 2.0), (3, 3, 4), m_roof),
    ('MAP_C_HOUSE_WEST', (-9, -5.5, 1.5), (5, 4, 3), m_building),
    ('MAP_C_DEPOT_SOUTH', (7, -8.0, 1.25), (7, 3, 2.5), m_roof),
]
for name, loc, size, material in structures:
    o = cube(name, loc, size, material, collections['MAP_C_STRUCTURES'], bevel=0.12)
    o['map_anchor'] = name

# NPCs persist independently of terrain.
npc_specs = [
    ('npc_guard_01', (-4.0, -2.0, 1.0), 'target_gate_north'),
    ('npc_vendor_01', (4.0, -3.0, 1.0), 'target_depot_south'),
    ('npc_scout_01', (2.0, 5.0, 1.0), 'target_tower_east'),
]
for npc_id, loc, target_id in npc_specs:
    body = cyl('NPC_' + npc_id, loc, 0.55, 2.0, m_npc, collections['NPC_RUNTIME'])
    body['npc_id'] = npc_id
    body['runtime_owned'] = True
    body['preserve_on_map_update'] = True
    body['target_anchor_id'] = target_id
    body['source_map'] = 'test_map_a'
    body['source_position'] = list(loc)
    body['destination_map'] = 'test_map_c'
    body['migration_state'] = 'pending'
    # head
    head = bpy.data.objects.new('NPC_HEAD_' + npc_id, None)
    head.empty_display_type = 'CIRCLE'
    head.empty_display_size = 0.5
    head.location = (loc[0], loc[1], loc[2] + 1.3)
    head.color = (0.15, 0.55, 1.0, 1.0)
    collections['NPC_RUNTIME'].objects.link(head)
    head['npc_id'] = npc_id
    head['runtime_owned'] = True

# Hidden NPCs stay in the runtime registry but do not receive a destination.
hidden_npc_specs = [
    ('npc_hidden_01', (-2.0, -9.0, 1.0)),
]
for npc_id, loc in hidden_npc_specs:
    body = cyl('NPC_' + npc_id, loc, 0.55, 2.0, m_npc, collections['NPC_RUNTIME'])
    body['npc_id'] = npc_id
    body['runtime_owned'] = True
    body['preserve_on_map_update'] = True
    body['in_game_visible'] = False
    body['requires_target'] = False
    body['migration_state'] = 'preserved_hidden'
    body.hide_viewport = True
    body.hide_render = True

# Target markers on map C.
target_specs = [
    ('target_gate_north', (0.0, 7.2, 0.12), 'MAP_C_GATE_NORTH'),
    ('target_depot_south', (7.0, -5.8, 0.12), 'MAP_C_DEPOT_SOUTH'),
    ('target_tower_east', (7.5, 4.8, 0.12), 'MAP_C_TOWER_EAST'),
]
for target_id, loc, anchor in target_specs:
    t = empty('TARGET_' + target_id, loc, collections['NPC_TARGETS_MAP_C'])
    t['target_anchor_id'] = target_id
    t['map_id'] = 'test_map_c'
    t['map_version'] = 'C.001'
    t['linked_structure'] = anchor
    t['occupancy_policy'] = 'one_npc'
    # small visible pad
    pad = cyl('PAD_' + target_id, (loc[0], loc[1], 0.08), 0.75, 0.12, m_target, collections['NPC_TARGETS_MAP_C'])
    pad['target_anchor_id'] = target_id
    pad['map_id'] = 'test_map_c'

# Labels are annotations only and are not gameplay dependencies.
text('LABEL_MAP_C', 'MAP C / TERRAIN READY', (0, 0, 0.2), 1.1, collections['ANNOTATIONS'], m_text)
text('LABEL_TERRAIN_DISABLED', 'OLD TERRAIN DISABLED', (-8, 10.5, 0.2), 0.65, collections['ANNOTATIONS'], m_text)
for target_id, loc, _ in target_specs:
    text('LABEL_' + target_id, target_id, (loc[0], loc[1], 0.25), 0.34, collections['ANNOTATIONS'], m_text)

# Camera and lighting
bpy.ops.object.light_add(type='AREA', location=(0, -4, 22))
key = bpy.context.object
key.name = 'TEST_KEY_LIGHT'
key.data.energy = 1800
key.data.shape = 'DISK'
key.data.size = 12
key.rotation_euler = (0.0, 0.0, 0.0)
move_to(key, collections['ANNOTATIONS'])

bpy.ops.object.camera_add(location=(31, -34, 29))
cam = bpy.context.object
cam.name = 'TEST_CAMERA'
cam.data.lens = 48
cam.rotation_euler = (math.radians(52), 0, math.radians(40))
move_to(cam, collections['ANNOTATIONS'])
scene.camera = cam
# Aim camera
def look_at(obj, target):
    obj.rotation_euler = (Vector(target) - obj.location).to_track_quat('-Z', 'Y').to_euler()
look_at(cam, (0, 0, 0))

scene.render.engine = 'BLENDER_WORKBENCH'
scene.render.resolution_x = 1100
scene.render.resolution_y = 800
scene.render.resolution_percentage = 100
scene.render.filepath = os.path.join(OUT_DIR, 'TestMap_C_preview.png')
scene.display.shading.light = 'STUDIO'
scene.display.shading.studio_light = 'paint.sl'
scene.display.shading.color_type = 'MATERIAL'
if scene.world is None:
    scene.world = bpy.data.worlds.new('TestMapC_World')
scene.world.color = (0.035, 0.045, 0.06)

# Manifest for the future loader/integration test.
npc_manifest = []
for npc_id, source, target_id in npc_specs:
    target = next(x for x in target_specs if x[0] == target_id)
    npc_manifest.append({
        'npc_id': npc_id,
        'source_map': 'test_map_a',
        'source_position': list(source),
        'destination_map': 'test_map_c',
        'target_anchor_id': target_id,
        'target_position': list(target[1]),
        'preserve_instance': True,
        'requires_target': True,
    })
hidden_manifest = [
    {
        'npc_id': npc_id,
        'source_map': 'test_map_a',
        'source_position': list(source),
        'preserve_instance': True,
        'in_game_visible': False,
        'requires_target': False,
        'target_anchor_id': None,
    }
    for npc_id, source in hidden_npc_specs
]
manifest = {
    'map_id': 'test_map_c',
    'version': 'C.001',
    'terrain': {
        'startup_policy': 'disabled',
        'collection': 'MAP_C_TERRAIN',
        'old_collection': 'MAP_A_TERRAIN_DISABLED',
    },
    'npc_policy': {
        'preserve_runtime_instances': True,
        'relocate_after_map_ready': True,
        'mapping_key': 'target_anchor_id',
        'hidden_npc_rule': 'preserve_without_target_assignment',
    },
    'npcs': npc_manifest,
    'hidden_npcs': hidden_manifest,
    'snapshots': {
        'staged': 'TestMap_C_staged.blend',
        'migrated': 'TestMap_C_migrated.blend',
    },
    'collections': {k: {'hidden_viewport': v.hide_viewport, 'hidden_render': v.hide_render, 'load_policy': v.get('load_policy')} for k, v in collections.items()},
    'acceptance': [
        'MAP_A_TERRAIN_DISABLED remains unloaded/hidden at startup',
        'NPC_RUNTIME objects survive map swap',
        'visible NPCs reach their target_anchor_id after MAP_C is ready',
        'hidden NPCs remain preserved and do not require a target anchor',
        'MAP_C terrain becomes available only after staging and validation',
    ],
}

# Save the staged state before relocating visible NPCs.
bpy.ops.wm.save_as_mainfile(filepath=STAGED_BLEND_PATH)

# Apply the migration result for the final snapshot: visible NPCs move to Map C targets.
for npc_id, _source, target_id in npc_specs:
    target = next(x for x in target_specs if x[0] == target_id)
    x, y, _ = target[1]
    body = bpy.data.objects.get('NPC_' + npc_id)
    head = bpy.data.objects.get('NPC_HEAD_' + npc_id)
    if body:
        body.location = (x, y, 1.0)
        body['current_position'] = [x, y, 1.0]
        body['migration_state'] = 'migrated'
    if head:
        head.location = (x, y, 2.3)

bpy.ops.wm.save_as_mainfile(filepath=BLEND_PATH)
with open(MANIFEST_PATH, 'w', encoding='utf-8') as f:
    json.dump(manifest, f, ensure_ascii=False, indent=2)
bpy.ops.render.render(write_still=True)
print('TEST_MAP_C_STAGED_BLEND=' + STAGED_BLEND_PATH)
print('TEST_MAP_C_MIGRATED_BLEND=' + BLEND_PATH)
print('TEST_MAP_C_MANIFEST=' + MANIFEST_PATH)
print('TEST_MAP_C_PREVIEW=' + scene.render.filepath)
