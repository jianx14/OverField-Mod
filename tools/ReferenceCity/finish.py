"""Run with Blender after build.py, preserves primary scene."""
import bpy,os,json,math
from mathutils import Vector
OUT=r'C:\Users\86156\Desktop\工具\mod\artifacts\reference-city'
sc=bpy.context.scene
# Export portable scene with all authored geometry and materials.
for o in list(sc.objects):
 if o.type=='FONT':
  bpy.context.view_layer.objects.active=o;o.select_set(True);bpy.ops.object.convert(target='MESH');o.select_set(False)
# Preserve the reviewed reference camera from the saved scene.
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT,'ReferenceCity.blend'))
bpy.ops.export_scene.gltf(filepath=os.path.join(OUT,'ReferenceCity.glb'),export_format='GLB',use_selection=False)
bpy.ops.object.select_all(action='DESELECT')
for o in sc.objects:
 if o.type=='MESH':o.select_set(True)
bpy.ops.export_scene.fbx(filepath=os.path.join(OUT,'ReferenceCity.fbx'),use_selection=True,object_types={'MESH'},axis_forward='-Z',axis_up='Y',add_leaf_bones=False,bake_anim=False)
bpy.ops.object.select_all(action='DESELECT')
meshes=[o for o in sc.objects if o.type=='MESH'];report={'status':'static-scene','unit':'metre; inferred from single view, not surveyed','objects':len(sc.objects),'mesh_objects':len(meshes),'triangles':sum(sum(len(p.vertices)-2 for p in o.data.polygons) for o in meshes),'empty_meshes':[o.name for o in meshes if len(o.data.vertices)==0],'materials':len(bpy.data.materials),'missing_materials':[o.name for o in meshes if not o.data.materials],'limitations':['Single supplied perspective, hidden facades inferred','Original game shaders/assets not required for this authored reconstruction','No runtime game integration validation']}
with open(os.path.join(OUT,'validation.json'),'w',encoding='utf8') as f:json.dump(report,f,ensure_ascii=False,indent=2)
sc.render.filepath=os.path.join(OUT,'reference-view.png');bpy.ops.render.render(write_still=True)
sc.camera.location=(37,-38,23);sc.camera.rotation_euler=(Vector((-5,8,5))-sc.camera.location).to_track_quat('-Z','Y').to_euler();sc.render.filepath=os.path.join(OUT,'shops.png');bpy.ops.render.render(write_still=True)
sc.camera.location=(50,-30,36);sc.camera.rotation_euler=(Vector((10,17,3))-sc.camera.location).to_track_quat('-Z','Y').to_euler();sc.render.filepath=os.path.join(OUT,'park.png');bpy.ops.render.render(write_still=True)
print('REFERENCE_CITY_FINISHED '+json.dumps(report))
