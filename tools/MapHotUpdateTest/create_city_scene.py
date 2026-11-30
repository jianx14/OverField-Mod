import bpy
import json
import math
import os
from mathutils import Vector

OUT_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..', 'artifacts', 'map-hot-update-test'))
os.makedirs(OUT_DIR, exist_ok=True)
BLEND_PATH = os.path.join(OUT_DIR, 'TestMap_C_City.blend')
MANIFEST_PATH = os.path.join(OUT_DIR, 'TestMap_C_City.manifest.json')
PREVIEW_PATH = os.path.join(OUT_DIR, 'TestMap_C_City_preview.png')
NPC_PARENT_NAME = '-------------------------------------------NPC(Clone)'

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.unit_settings.system = 'METRIC'
scene.unit_settings.scale_length = 1.0
scene['map_id'] = 'test_map_c_city'
scene['map_version'] = 'C.CITY.001'
scene['terrain_load_policy'] = 'disabled_at_startup'
scene['npc_parent'] = NPC_PARENT_NAME
scene['npc_filter'] = 'entity_type == human'

root = bpy.data.collections.new('CITY_TEST_ROOT')
scene.collection.children.link(root)
cols = {}
for n in ['CITY_TERRAIN', 'CITY_BUILDINGS', 'CITY_ROADS', 'NPC_RUNTIME', 'ANNOTATIONS']:
    c = bpy.data.collections.new(n)
    root.children.link(c)
    cols[n] = c
cols['CITY_TERRAIN']['load_policy'] = 'load_after_update_ready'
cols['NPC_RUNTIME']['load_policy'] = 'always_loaded'

# materials
def make_mat(name, color, rough=0.7):
    m = bpy.data.materials.new(name)
    m.diffuse_color = (*color, 1)
    m.use_nodes = True
    bsdf = m.node_tree.nodes.get('Principled BSDF')
    if bsdf:
        bsdf.inputs['Base Color'].default_value = (*color, 1)
        bsdf.inputs['Roughness'].default_value = rough
    return m
m_ground = make_mat('City_Ground', (0.18, 0.25, 0.19))
m_road = make_mat('City_Road', (0.09, 0.10, 0.12))
m_sidewalk = make_mat('City_Sidewalk', (0.42, 0.43, 0.39))
m_building_a = make_mat('Building_A', (0.48, 0.34, 0.24))
m_building_b = make_mat('Building_B', (0.28, 0.38, 0.50))
m_building_c = make_mat('Building_C', (0.55, 0.48, 0.29))
m_npc = make_mat('NPC_Human', (0.12, 0.42, 0.88))
m_skin = make_mat('NPC_Skin', (0.72, 0.42, 0.25))
m_text = make_mat('Annotation', (0.95, 0.95, 0.95))

def move_to(obj, col):
    for c in list(obj.users_collection):
        c.objects.unlink(obj)
    col.objects.link(obj)

def cube(name, loc, size, material, col, bevel=0.0):
    bpy.ops.mesh.primitive_cube_add(location=loc)
    o = bpy.context.object
    o.name = name
    o.scale = (size[0]/2, size[1]/2, size[2]/2)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    o.data.materials.append(material)
    move_to(o, col)
    if bevel:
        mod = o.modifiers.new('BuildingEdge', 'BEVEL')
        mod.width = bevel
        mod.segments = 2
    return o

def cyl(name, loc, radius, depth, material, col, vertices=16):
    bpy.ops.mesh.primitive_cylinder_add(vertices=vertices, radius=radius, depth=depth, location=loc)
    o = bpy.context.object
    o.name = name
    o.data.materials.append(material)
    move_to(o, col)
    return o

def empty(name, loc, col):
    o = bpy.data.objects.new(name, None)
    o.empty_display_type = 'PLAIN_AXES'
    o.empty_display_size = 0.7
    o.location = loc
    col.objects.link(o)
    return o

def label(name, text_value, loc, size=0.65):
    cu = bpy.data.curves.new(name + '_Curve', 'FONT')
    cu.body = text_value
    cu.align_x = 'CENTER'
    cu.size = size
    cu.extrude = 0.012
    o = bpy.data.objects.new(name, cu)
    cols['ANNOTATIONS'].objects.link(o)
    o.location = loc
    o.rotation_euler = (math.radians(72), 0, 0)
    cu.materials.append(m_text)
    return o

# City shell: only architectural blocks and roads, no item props.
cube('CITY_TERRAIN_ROOT', (0, 0, -0.5), (36, 30, 1), m_ground, cols['CITY_TERRAIN'])
cube('ROAD_NORTH_SOUTH', (0, 0, 0.03), (5.5, 30, 0.08), m_road, cols['CITY_ROADS'])
cube('ROAD_EAST_WEST', (0, 0, 0.04), (36, 5.5, 0.08), m_road, cols['CITY_ROADS'])
for x, y, sx, sy in [(-13, -10, 8, 6), (-13, 10, 8, 6), (13, -10, 8, 6), (13, 10, 8, 6)]:
    cube('SIDEWALK_BLOCK_%s_%s' % (x, y), (x, y, 0.08), (sx, sy, 0.16), m_sidewalk, cols['CITY_ROADS'])

buildings = [
    ('CITY_BLOCK_A', (-13, -10, 3.0), (8, 6, 6), m_building_a),
    ('CITY_BLOCK_B', (-13, 10, 5.0), (8, 6, 10), m_building_b),
    ('CITY_BLOCK_C', (13, -10, 4.0), (8, 6, 8), m_building_c),
    ('CITY_BLOCK_D', (13, 10, 6.0), (8, 6, 12), m_building_b),
    ('CITY_HALL', (0, 12.0, 3.5), (6, 4, 7), m_building_c),
    ('CITY_APARTMENT', (0, -12.0, 7.0), (6, 4, 14), m_building_a),
]
for name, loc, size, material in buildings:
    o = cube(name, loc, size, material, cols['CITY_BUILDINGS'], bevel=0.16)
    o['entity_type'] = 'building'
    o['map_id'] = 'test_map_c_city'

# Exact runtime NPC parent. Only human assemblies are linked below it.
npc_parent = bpy.data.objects.new(NPC_PARENT_NAME, None)
npc_parent.empty_display_type = 'PLAIN_AXES'
npc_parent.empty_display_size = 0.4
npc_parent['entity_type'] = 'npc_container'
npc_parent['contains_only'] = 'human_npc'
npc_parent['exclude_items'] = True
cols['NPC_RUNTIME'].objects.link(npc_parent)

# Extracted from Resource/Excel/NPC.json: entries with a real character prefab.
# These are game NPC definitions, not invented citizens or item objects.
npc_specs = [
    (10001, 'NPC_绫_咖啡店妹妹'), (10002, 'NPC_梓_咖啡店姐姐'),
    (10003, 'NPC_雪莉_杂货店'), (10004, 'NPC_理查德_服装店'),
    (10005, 'NPC_芳汀_引导内勤'), (10006, 'NPC_荧荧_引导助理'),
    (10007, 'NPC_夕月_饰品店'), (10008, 'NPC_常苔石_海边小摊'),
    (10009, 'NPC_波特_探索部部长'), (10010, 'NPC_咲'),
    (10011, 'NPC_孙女'), (10012, 'NPC_光_神秘少女'),
    (10013, 'NPC_直辉'), (10014, 'NPC_朵拉'),
    (10015, 'NPC_碧娜托尔纳博士'), (10016, 'NPC_潘恩'),
    (10017, 'NPC_[11]'), (10018, 'NPC_光'),
    (10019, 'NPC_格'), (10020, 'NPC_珂'),
    (10021, 'NPC_莉'), (10022, 'NPC_爱'),
    (10023, 'NPC_洛'), (10201, 'NPC_蓝_菇菇玩偶装'),
    (10202, 'NPC_蓝_菇菇玩偶装'), (10223, 'NPC_爱'),
    (10231, 'NPC_寅'), (10241, 'NPC_洛'),
    (10251, 'NPC_直辉_Fashion_1002'), (10261, 'NPC_孙女'),
    (10291, 'NPC_坨坨'), (10301, 'NPC_老李沙袋测试'),
    (10311, 'NPC_兔'),
]

def make_human(npc_id, loc, prefab):
    actor = bpy.data.objects.new('HUMAN_' + npc_id, None)
    actor.empty_display_type = 'CIRCLE'
    actor.empty_display_size = 0.45
    actor.location = loc
    actor.parent = npc_parent
    actor['entity_type'] = 'human'
    actor['npc_id'] = npc_id
    actor['source_prefab'] = prefab
    actor['role'] = 'game_npc'
    actor['is_item'] = False
    actor['preserve_on_map_update'] = True
    cols['NPC_RUNTIME'].objects.link(actor)
    # all descendants are body parts, never props or item objects
    body = cyl('HUMAN_BODY_' + npc_id, (loc[0], loc[1], loc[2] + 1.05), 0.35, 1.25, m_npc, cols['NPC_RUNTIME'])
    body.parent = actor
    body['entity_type'] = 'human_body'
    body['npc_id'] = npc_id
    body['is_item'] = False
    head = bpy.data.objects.new('HUMAN_HEAD_' + npc_id, None)
    head.empty_display_type = 'SPHERE'
    head.empty_display_size = 0.38
    head.location = (loc[0], loc[1], loc[2] + 1.95)
    head.parent = actor
    head['entity_type'] = 'human_head'
    head['npc_id'] = npc_id
    head['is_item'] = False
    cols['NPC_RUNTIME'].objects.link(head)
    # two simple legs remain part of the same person
    for side, dx in [('L', -0.16), ('R', 0.16)]:
        leg = cyl('HUMAN_LEG_%s_%s' % (npc_id, side), (loc[0] + dx, loc[1], loc[2] + 0.35), 0.11, 0.7, m_npc, cols['NPC_RUNTIME'], vertices=12)
        leg.parent = actor
        leg['entity_type'] = 'human_body'
        leg['npc_id'] = npc_id
        leg['is_item'] = False
    return actor

for index, (npc_id, prefab) in enumerate(npc_specs):
    # Place the extracted NPC definitions around the city streets in a deterministic grid.
    col = index % 6
    row = index // 6
    x = -10.0 + col * 4.0
    y = -7.0 + row * 3.5
    make_human('npc_' + str(npc_id), (x, y, 0.0), prefab)

label('CITY_TITLE', 'CITY MAP C / HUMAN NPC TEST', (0, 0, 0.25), 0.95)
label('NPC_PARENT_LABEL', 'NPC(Clone): HUMANS ONLY', (0, -5.2, 0.25), 0.5)

# Lighting and camera
bpy.ops.object.light_add(type='AREA', location=(0, -2, 28))
light = bpy.context.object
light.name = 'CITY_KEY_LIGHT'
light.data.energy = 2400
light.data.shape = 'DISK'
light.data.size = 16
move_to(light, cols['ANNOTATIONS'])

bpy.ops.object.camera_add(location=(37, -40, 34))
cam = bpy.context.object
cam.name = 'CITY_CAMERA'
cam.data.lens = 52
cam.rotation_euler = (0, 0, 0)
move_to(cam, cols['ANNOTATIONS'])
cam.rotation_euler = (Vector((0, 0, 0)) - cam.location).to_track_quat('-Z', 'Y').to_euler()
scene.camera = cam

scene.render.engine = 'BLENDER_WORKBENCH'
scene.render.resolution_x = 1200
scene.render.resolution_y = 820
scene.render.resolution_percentage = 100
scene.render.filepath = PREVIEW_PATH
scene.display.shading.light = 'STUDIO'
scene.display.shading.studio_light = 'paint.sl'
scene.display.shading.color_type = 'MATERIAL'
if scene.world is None:
    scene.world = bpy.data.worlds.new('CityTestWorld')
scene.world.color = (0.035, 0.045, 0.06)

manifest = {
    'map_id': 'test_map_c_city',
    'version': 'C.CITY.001',
    'terrain': {'startup_policy': 'disabled', 'load_after': 'staged_and_validated', 'collection': 'CITY_TERRAIN'},
    'npc_parent': NPC_PARENT_NAME,
    'npc_selection_rule': {'include': "entity_type == 'human'", 'exclude': "is_item == true", 'hidden_npcs_without_target': True},
    'npcs': [{'npc_id': 'npc_' + str(npc_id), 'game_npc_id': npc_id, 'source_prefab': prefab, 'preserve_instance': True, 'entity_type': 'human'} for npc_id, prefab in npc_specs],
    'excluded_content': ['items', 'props', 'furniture', 'pickup_objects', 'decorative_npc_inventory'],
    'acceptance': [
        'NPC parent exists with exact requested name',
        'all descendants under NPC parent are human actors or human body parts',
        'no item objects are assigned to NPC parent',
        'city terrain remains disabled during startup',
    ],
}

bpy.ops.wm.save_as_mainfile(filepath=BLEND_PATH)
with open(MANIFEST_PATH, 'w', encoding='utf-8') as f:
    json.dump(manifest, f, ensure_ascii=False, indent=2)
bpy.ops.render.render(write_still=True)
print('CITY_BLEND=' + BLEND_PATH)
print('CITY_MANIFEST=' + MANIFEST_PATH)
print('CITY_PREVIEW=' + PREVIEW_PATH)
