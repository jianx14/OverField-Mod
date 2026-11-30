import bpy, os, sys, json
from mathutils import Vector
ROOT=r'C:\Users\86156\Desktop\工具\mod'; OUT=os.path.join(ROOT,'artifacts','coastal-city')
mode=sys.argv[sys.argv.index('--')+1] if '--' in sys.argv else 'export'
if mode=='export':
 bpy.ops.object.select_all(action='DESELECT')
 for o in bpy.data.collections['CoastalCity'].objects:
  if o.type=='MESH' or o.name.startswith('AxisProbe_'):o.select_set(True)
 # Unity 2021 probes measured default (-X,-Y,Z) signs before Y-up conversion.
 # Pre-rotate export geometry 180 degrees around Z (determinant +1); restore source finally.
 from mathutils import Matrix
 mirror=Matrix.Diagonal((-1,-1,1,1));chosen=list(bpy.context.selected_objects)
 def reflect():
  for o in chosen:
   if o.type=='MESH':o.data.transform(mirror);o.data.update()
   else:o.location.x=-o.location.x;o.location.y=-o.location.y
 reflect()
 try:
  bpy.ops.export_scene.fbx(filepath=os.path.join(OUT,'CoastalCity.fbx'),use_selection=True,object_types={'MESH','EMPTY'},global_scale=1,apply_unit_scale=True,apply_scale_options='FBX_SCALE_ALL',axis_forward='-Z',axis_up='Y',use_mesh_modifiers=True,mesh_smooth_type='FACE',add_leaf_bones=False,bake_anim=False,path_mode='AUTO')
 finally:reflect()
 print('CITY_EXPORT_OK '+str(os.path.getsize(os.path.join(OUT,'CoastalCity.fbx'))))
else:
 sc=bpy.context.scene;sc.cycles.samples=24
 views=[('CoastalCity_overview',(155,-190,155),(0,-5,0),True,218),('CoastalCity_shops',(16,-31,4.5),(0,-10,3),False,28),('CoastalCity_waterfront',(44,-75,13),(-12,-49,3),False,32)]
 for name,pos,target,ortho,value in views:
  cam=sc.camera;cam.location=pos;cam.rotation_euler=(Vector(target)-cam.location).to_track_quat('-Z','Y').to_euler()
  cam.data.type='ORTHO' if ortho else 'PERSP'
  if ortho:cam.data.ortho_scale=value
  else:cam.data.lens=value
  sc.render.resolution_x=1600;sc.render.resolution_y=1100
  sc.render.filepath=os.path.join(OUT,name+'.png');bpy.ops.render.render(write_still=True)
 print('CITY_PREVIEW_OK')
