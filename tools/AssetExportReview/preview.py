import bpy,json,math
from pathlib import Path
from mathutils import Vector
root=Path('C:/Users/86156/Desktop/工具/mod');out=root/'artifacts/asset-export-review-20261210'
rows=json.loads((out/'blender-import-samples.json').read_text(encoding='utf-8'))['results']
for row in rows:
 bpy.ops.wm.read_factory_settings(use_empty=True);bpy.ops.import_scene.fbx(filepath=row['file'],use_anim=False)
 bpy.context.view_layer.update()
 meshes=[o for o in bpy.data.objects if o.type=='MESH']
 deps=bpy.context.evaluated_depsgraph_get()
 corners=[o.matrix_world@Vector(p) for ob in meshes for o in [ob.evaluated_get(deps)] for p in o.bound_box]
 lo=Vector(tuple(min(v[i] for v in corners) for i in range(3)));hi=Vector(tuple(max(v[i] for v in corners) for i in range(3)));center=(lo+hi)/2;size=max(hi-lo)
 bpy.ops.object.camera_add(location=center+Vector((1.2,-2.1,1.05))*size);cam=bpy.context.object;cam.rotation_euler=(center-cam.location).to_track_quat('-Z','Y').to_euler();cam.data.type='ORTHO';cam.data.ortho_scale=size*1.4;cam.data.clip_start=max(size/1000,0.00001);cam.data.clip_end=max(size*100,10)
 scene=bpy.context.scene;scene.camera=cam;scene.render.engine='BLENDER_WORKBENCH';scene.render.resolution_x=600;scene.render.resolution_y=600;scene.render.resolution_percentage=100
 sh=scene.display.shading;sh.light='STUDIO';sh.color_type='TEXTURE';sh.show_shadows=True;sh.show_cavity=True;sh.cavity_type='BOTH';sh.background_type='VIEWPORT';sh.background_color=(0.12,0.12,0.12)
 scene.render.filepath=str(out/(row['kind']+'.png'));bpy.ops.render.render(write_still=True)
print('PREVIEWS_OK')
