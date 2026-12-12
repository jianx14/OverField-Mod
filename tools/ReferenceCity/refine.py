import bpy,os,sys,math,random
from mathutils import Vector
ROOT=r'C:\Users\86156\Desktop\工具\mod';sys.path.insert(0,ROOT+r'\tools\ReferenceCity')
# Reuse builder's authored helper functions without re-executing scene construction.
p=ROOT+r'\tools\ReferenceCity\build.py'
s=open(p,encoding='utf8').read();s=s[s.index('M={}'):s.index('base();lighting()')]
sc=bpy.context.scene
exec(compile(s,p,'exec'))
# Restore material dictionary from loaded scene.
M.update({m.name:m for m in bpy.data.materials})
random.seed(31)
# Shift backdrop to break the wall of matching office towers.
for o in list(sc.objects):
 if o.name.startswith('REF_CityTower'):
  if o.location.length==0:pass
# Main camera closer to the picture's frontal view.
cam=sc.camera;cam.location=(18,-53,36);cam.rotation_euler=(Vector((0,10,5))-cam.location).to_track_quat('-Z','Y').to_euler();cam.data.lens=44
# Rear crossing road, rear shops with rooftop fittings.
box('RearStreet',(4,32,.04),(31,5,.12),'road')
for x in range(-9,18,3):box('RearLane',(x,32,.11),(1.5,.06,.02),'white')
box('RoofBlueCanopy',(.5,10.5,10.1),(6.3,5,.18),'blue')
for i in range(24):box('CanopyStripe',(-2.5+i*.26,7.92,9.55),(.12,.1,.95),'stripe')
for x in [-9,-7.7,-6.4]:
 sphere('BloomHedge',(x,1.1,7.5),(.65,.4,.4),'grass')
 for j in range(8):sphere('BloomWhiteFlowers',(x+random.uniform(-.5,.5),.8,7.5+random.random()*.5),(.06,.06,.07),'white')
box('RoofBloomHedge',(-4,3.5,10.3),(2,1.1,.9),'grass')
# Cafe sign, recessed angled-looking upper windows and hanging pots.
box('CafeUpperGlass',(-16,1.78,6.6),(6.9,.09,1.15),'glass')
for x in [-19.4,-17.7,-16,-14.3,-12.6]:box('CafeUpperFrame',(x,1.69,6.6),(.07,.08,1.2),'white')
box('CafeRoundSign',(-13,1.18,4.9),(2.6,.22,1.25),'wood');text('COFFEE',(-13,1.04,4.72),.3)
for x in [-19.7,-18.8,-17.9]:
 box('WallPot',(x,1.55,5.1),(.45,.4,.45),'wood');sphere('WallPlant',(x,1.4,5.6),(.36,.3,.43),'grass')
for x,y in [(-15,7),(-19,10),(-23,25)]:
 box('RoofHatch',(x,y,11.2),(2,2,1.2),'wall');box('Vent',(x+.5,y+.5,12),(1,1,.4),'roof')
# Both sides of billboard are graphic panels. Facing camera front on west side.
for side in [-1,1]:
 box('BillboardArt',(19+side*.195,-6,5.8),(.035,9.4,4.4),'pink')
 # Abstract mint drink illustration and large pale heading.
 mat=material('Mint',(.53,.92,.84));sphere('DrinkArt',(19+side*.235,-4.4,5.55),(.04,1.05,1.3),mat)
 for y in [-9.3,-8.8,-8.3,-7.8,-7.3]:box('BillboardHeading',(19+side*.24,y,7.25),(.045,.3,.46),'white')
 beam('DrinkStraw',(19+side*.25,-4.3,5.7),(19+side*.25,-3.8,7.2),.06,'white')
# Rebuild vegetation as separately batchable assets.
for o in list(sc.objects):
 if o.name.startswith('REF_VEG_'):bpy.data.objects.remove(o,do_unlink=True)
import vegetation
from types import SimpleNamespace
vegetation.build(SimpleNamespace(box=box,sphere=sphere,beam=beam,mesh=mesh,material=material))
sc.cycles.samples=48;sc.render.resolution_x=1500;sc.render.resolution_y=1000
bpy.ops.wm.save_as_mainfile(filepath=ROOT+r'\artifacts\reference-city\ReferenceCity.blend')
sc.render.filepath=ROOT+r'\artifacts\reference-city\reference-view.png';bpy.ops.render.render(write_still=True)
