import bpy
import json
import sys

blend = sys.argv[-1]
bpy.ops.wm.open_mainfile(filepath=blend)
parent = bpy.data.objects.get('-------------------------------------------NPC(Clone)')
assert parent is not None
all_desc = []
def walk(t):
    for c in t.children:
        all_desc.append(c)
        walk(c)
walk(parent)
assert len(parent.children) == 33, len(parent.children)
assert len(all_desc) > len(parent.children)
for obj in all_desc:
    assert obj.get('is_item') is False, obj.name
    assert str(obj.get('entity_type', '')).startswith('human'), (obj.name, obj.get('entity_type'))
assert parent.get('exclude_items') is True
print(json.dumps({
    'status': 'PASS',
    'npc_parent': parent.name,
    'npc_actor_count': len(parent.children),
    'human_descendant_count': len(all_desc),
    'item_descendants': 0,
    'sample_ids': [c.get('npc_id') for c in list(parent.children)[:5]],
}, ensure_ascii=False))
