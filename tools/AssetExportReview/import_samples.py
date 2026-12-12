import bpy,json
from pathlib import Path
root=Path('C:/Users/86156/Desktop/工具/mod')
out=root/'artifacts/asset-export-review-20261210';out.mkdir(parents=True,exist_ok=True)
choices=[('clothing',root/'artifacts/wearable-export-20261210/models/fashion_01_skin/Fashion_01@Skin_body/Fashion_01@Skin_body.fbx'),('hat',root/'artifacts/wearable-export-20261210/models/fashion_02_skin/Fashion_02@Skin_hat/Fashion_02@Skin_hat.fbx'),('chair',next((root/'artifacts/furniture-export-20261210/models').rglob('yizi.fbx'))),('tent',next((root/'artifacts/furniture-export-20261210/models').rglob('zhangpeng.fbx')))]
choices.append(('hair',root/'artifacts/wearable-export-20261210/models/fashion_fashion_107/Fashion_107@hair_avatar/Fashion_107@hair_avatar.fbx'))
froot=root/'artifacts/furniture-export-20261210'
furniture=json.loads((froot/'results.json').read_text(encoding='utf-8-sig'))
fskin=next(r for r in furniture if r['status']=='ok' and r['skinning']=='skinned')
choices.append(('rigged_furniture',froot/fskin['file']))
results=[]
for kind,path in choices:
 bpy.ops.wm.read_factory_settings(use_empty=True)
 bpy.ops.import_scene.fbx(filepath=str(path),use_anim=False)
 meshes=[o for o in bpy.data.objects if o.type=='MESH'];arms=[o for o in bpy.data.objects if o.type=='ARMATURE']
 links=[o for o in meshes if any(m.type=='ARMATURE' and m.object in arms for m in o.modifiers)]
 bones=sum(len(a.data.bones) for a in arms)
 # Check imported parent hierarchy and whether a weighted bone can deform the imported mesh.
 deformation=False
 for obj in links:
  arm=next(m.object for m in obj.modifiers if m.type=='ARMATURE')
  used=[g.name for g in obj.vertex_groups if g.name in arm.pose.bones and any(any(x.group==g.index and x.weight>0 for x in v.groups) for v in obj.data.vertices)]
  if not used:continue
  bpy.context.view_layer.update();deps=bpy.context.evaluated_depsgraph_get();ev=obj.evaluated_get(deps);before=[v.co.copy() for v in ev.data.vertices]
  bone=arm.pose.bones[used[0]];bone.location.x+=0.1;bpy.context.view_layer.update();ev=obj.evaluated_get(bpy.context.evaluated_depsgraph_get());after=[v.co.copy() for v in ev.data.vertices]
  deformation=any((a-b).length>1e-7 for a,b in zip(after,before));bone.location.x-=0.1
  if deformation:break
 row={'kind':kind,'file':str(path),'meshes':len(meshes),'vertices':sum(len(o.data.vertices) for o in meshes),'armatures':len(arms),'bones':bones,'parented_bones':sum(b.parent is not None for a in arms for b in a.data.bones),'meshes_with_armature_modifier':len(links),'weighted_bone_deformation':deformation,'missing_images':[im.filepath for im in bpy.data.images if im.source=='FILE' and not Path(bpy.path.abspath(im.filepath)).is_file()]}
 row['status']='pass' if row['vertices']>0 and not row['missing_images'] and (not links or deformation) else 'fail'
 results.append(row)
(out/'blender-import-samples.json').write_text(json.dumps({'blender':bpy.app.version_string,'results':results},ensure_ascii=False,indent=2),encoding='utf-8')
print('HEADLESS '+json.dumps({'blender':bpy.app.version_string,'results':results},ensure_ascii=False))
