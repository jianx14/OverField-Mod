import bpy
import json
import os
import sys

blend = sys.argv[-1]
bpy.ops.wm.open_mainfile(filepath=blend)
scene = bpy.context.scene
root = bpy.data.collections.get('HOT_UPDATE_TEST')
assert root is not None
old = bpy.data.collections.get('MAP_A_TERRAIN_DISABLED')
assert old is not None and old.hide_viewport and old.hide_render
runtime = bpy.data.collections.get('NPC_RUNTIME')
assert runtime is not None
visible = []
hidden = []
for obj in runtime.objects:
    npc_id = obj.get('npc_id')
    if not npc_id or not obj.name.startswith('NPC_') or obj.name.startswith('NPC_HEAD_'):
        continue
    if obj.get('in_game_visible', True):
        visible.append(obj)
        assert obj.get('target_anchor_id')
    else:
        hidden.append(obj)
        assert obj.get('target_anchor_id') is None
        assert obj.get('requires_target') is False
assert len(visible) == 3, len(visible)
assert len(hidden) == 1, len(hidden)
print(json.dumps({
    'blend': blend,
    'map_id': scene.get('map_id'),
    'map_version': scene.get('map_version'),
    'old_terrain_hidden': old.hide_viewport and old.hide_render,
    'visible_npcs': [o.get('npc_id') for o in visible],
    'hidden_npcs_without_targets': [o.get('npc_id') for o in hidden],
    'status': 'PASS'
}, ensure_ascii=False))
