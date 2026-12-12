import bpy,os,sys,math,random
from mathutils import Vector
ROOT=r'C:\Users\86156\Desktop\工具\mod';sys.path.insert(0,ROOT+r'\tools\ReferenceCity')
p=ROOT+r'\tools\ReferenceCity\build.py';src=open(p,encoding='utf8').read();src=src[src.index('M={}'):src.index('base();lighting()')];sc=bpy.context.scene;exec(compile(src,p,'exec'));M.update({m.name:m for m in bpy.data.materials});random.seed(83)
for o in list(sc.objects):
 if o.name.startswith('REF_VEG_'):bpy.data.objects.remove(o,do_unlink=True)
import vegetation
from types import SimpleNamespace
vegetation.build(SimpleNamespace(box=box,sphere=sphere,beam=beam,mesh=mesh,material=material))
# Shift skyline away from shop roofs, varying silhouettes.
for o in sc.objects:
 if o.type!='MESH' or not o.name.startswith('REF_') or o.name.startswith('REF_VEG'):continue
 points=[o.matrix_world@Vector(v) for v in o.bound_box];cy=sum(v.y for v in points)/8
 if cy>37 and cy<70:
  cx=sum(v.x for v in points)/8;o.location.y+=15;o.scale.z=.75 if cx>3 else 1.05
# Billboard turned toward the reference camera.
for o in sc.objects:
 if any(k in o.name for k in ['Billboard','DrinkArt','DrinkStraw']):
  pivot=Vector((19,-6,0));ang=math.radians(-40);co,si=math.cos(ang),math.sin(ang)
  if o.type=='MESH':
   for v in o.data.vertices:
    d=v.co-pivot;v.co=(pivot.x+d.x*co-d.y*si,pivot.y+d.x*si+d.y*co,v.co.z)
# Populate lower park with flowers, path and raised kerbs.
box('ParkFrontWalk',(29,3,.12),(25,2.8,.22),'stone')
for y in [2,4]:box('ParkFrontKerb',(29,y,.23),(25,.15,.30),'white')
# Billboard graphic copy on front for readable lettering.
# Small flower boxes on bloom facade and rooftop hedge detailing.
for x in [-8.7,-8.2,-7.7,-7.2,-6.7]:
 for j in range(8):sphere('FlowerSpray',(x+random.uniform(-.16,.16),.85,7.5+random.random()*.5),(.065,.055,.09),'white')
for x in [0,1,2]:
 for y in [2.1,2.5]:sphere('RoofHedgeLeaves',(x,y,9.6),(.65,.40,.38),'grass')
sc.camera.location=(30,-62,43);sc.camera.rotation_euler=(Vector((4,13,5))-sc.camera.location).to_track_quat('-Z','Y').to_euler();sc.camera.data.lens=43
sc.cycles.samples=48;sc.render.resolution_x=1600;sc.render.resolution_y=1050
bpy.ops.wm.save_as_mainfile(filepath=ROOT+r'\artifacts\reference-city\ReferenceCity.blend');sc.render.filepath=ROOT+r'\artifacts\reference-city\reference-view.png';bpy.ops.render.render(write_still=True)
