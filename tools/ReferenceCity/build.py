import bpy,math,os,sys,random,json
from mathutils import Vector
sys.path.insert(0,os.path.dirname(__file__))
from spec import *
os.makedirs(OUT,exist_ok=True)
random.seed(71)
bpy.ops.wm.read_factory_settings(use_empty=True)
sc=bpy.context.scene;sc.unit_settings.system='METRIC';sc.unit_settings.scale_length=1
M={}
def material(n,c):
 if n in M:return M[n]
 m=bpy.data.materials.new(n);m.diffuse_color=(*c,1);m.use_nodes=True;p=m.node_tree.nodes.get('Principled BSDF');p.inputs['Base Color'].default_value=(*c,1);p.inputs['Roughness'].default_value=.68;M[n]=m;return m
for n,c in {'white':(.86,.86,.80),'cream':(.68,.59,.46),'wall':(.72,.73,.71),'dark':(.055,.075,.08),'glass':(.12,.24,.29),'glasslight':(.28,.43,.48),'roof':(.40,.43,.44),'wood':(.18,.115,.075),'blue':(.12,.35,.56),'stripe':(.67,.76,.76),'brick':(.43,.20,.13),'stone':(.43,.45,.43),'road':(.065,.075,.085),'gold':(.88,.65,.20),'pink':(.94,.40,.62),'grass':(.32,.55,.16),'sea':(.18,.52,.61)}.items():material(n,c)
def mesh(n,v,f,m):
 me=bpy.data.meshes.new(n);me.from_pydata(v,[],f);me.update();o=bpy.data.objects.new('REF_'+n,me);sc.collection.objects.link(o);o.data.materials.append(M[m] if isinstance(m,str) else m);return o
def box(n,p,s,m):
 x,y,z=p;a,b,c=[q/2 for q in s];return mesh(n,[(x+i*a,y+j*b,z+k*c) for i,j,k in [(-1,-1,-1),(1,-1,-1),(1,1,-1),(-1,1,-1),(-1,-1,1),(1,-1,1),(1,1,1),(-1,1,1)]],[(0,3,2,1),(4,5,6,7),(0,1,5,4),(1,2,6,5),(2,3,7,6),(3,0,4,7)],m)
def beam(n,a,b,r,m):
 d=Vector(b)-Vector(a);bpy.ops.mesh.primitive_cone_add(vertices=8,radius1=r,radius2=r*.85,depth=d.length,location=(Vector(a)+Vector(b))/2);o=bpy.context.object;o.name='REF_'+n;o.rotation_euler=d.to_track_quat('Z','Y').to_euler();o.data.materials.append(M[m] if isinstance(m,str) else m);return o
def sphere(n,p,s,m):
 bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=2,radius=1,location=p);o=bpy.context.object;o.name='REF_'+n;o.scale=s;o.data.materials.append(M[m] if isinstance(m,str) else m);return o
def text(body,p,size=.4,mat='white'):
 cu=bpy.data.curves.new('Letter','FONT');cu.body=body;cu.align_x='CENTER';cu.size=size;cu.extrude=.005;o=bpy.data.objects.new('REF_Sign_'+body,cu);sc.collection.objects.link(o);o.location=p;o.rotation_euler=(math.pi/2,0,0);o.data.materials.append(M[mat]);return o
def window(x,y,z,w,h):
 box('WindowFrame',(x,y,z),(w+.16,.14,h+.16),'white');box('WindowGlass',(x,y-.09,z),(w,.045,h),'glass');box('Mullion',(x,y-.13,z),(.045,.04,h),'dark')
def base():
 box('Land',(-2,14,-.6),(100,110,1),'stone');box('Sea',(110,90,-.8),(180,220,.2),'sea')
 box('MainRoad',(11.5,16,-.04),(6.5,95,.12),'road');box('FrontRoad',(-6,-22,-.04),(60,6,.12),'road');box('EastPark',(29,27,.15),(25,47,.5),'grass')
 # Plaza and curb, staggered large-format paving.
 for j in range(28):
  y=-18+j*1.18
  for i in range(31):
   x=-25+i*1.05+(.5 if j%2 else 0)
   if x>7.5:continue
   color='Pave'+str((i*3+j*7)%7);material(color,(.46+((i+j)%7)*.018,.47+((i+j)%7)*.018,.45+((i+j)%7)*.018));box('Paver',(x,y,.035),(1.025,1.155,.10),color)
 for y in range(-16,59,2):
  box('WestCurb',(7.95,y,.12),(.3,1.98,.28),'white');box('EastCurb',(15.1,y,.12),(.3,1.98,.28),'white')
 for x in range(-29,8,2):box('FrontCurb',(x,-18.7,.12),(1.98,.3,.28),'white')
 for dx in [-.11,.11]:box('YellowLane',(11.5+dx,16,.035),(.055,95,.015),'gold')
 for y in [-24.1,-23.9]:box('FrontYellow',(-6,y,.035),(60,.06,.015),'gold')
 for i in range(8):box('Crosswalk',(8.5+i*.8,4,.045),(.4,3,.018),'white')
 box('ParkWalk',(18,27,.14),(4,47,.22),'stone');box('ParkCrossWalk',(29,11,.16),(26,3,.24),'stone')
 # Shops, corresponding directly to the picture.
 box('CafeBody',(-16,8.5,5.25),(10.5,13,10.5),'cream');box('CafeCornice',(-16,8.5,10.6),(10.9,13.3,.35),'white')
 box('CafeUpperPanel',(-16,1.92,8.15),(9.5,.16,3.5),'white')
 for x in [-19.2,-16,-12.8]:
  window(x,1.9,2.15,2.0,3.0);box('CafeArchLintel',(x,1.73,3.7),(2.2,.24,.17),'white')
 box('CafeSign',(-16,1.6,4.4),(9.4,.35,.9),'wood');text('CAFE  KOMOREBI',(-16,1.38,4.15),.51)
 for i in range(12):
  o=box('CafeAwning',(-20.4+i*.8,.7,3.9),(.79,2.1,.12),'cream' if i%2 else 'white');o.rotation_euler.x=.14
 # Main white gable shop: tall triangular glazed facade.
 x=-6.5;front=2
 box('BloomBody',(x,8.5,5),(8,13,10),'wall');box('BloomBase',(x,front-.12,.4),(8.2,.4,.8),'white')
 verts=[(x-4,front,10),(x+4,front,10),(x,front,14),(x-4,15,10),(x+4,15,10),(x,15,14)]
 mesh('GableVolume',verts,[(0,1,2),(3,5,4),(0,3,4,1),(0,2,5,3),(1,4,5,2)],'wall')
 for side in [-1,1]:
  a=(x+side*4.4,1.5,9.9);b=(x,1.5,14.3);c=(x,15.5,14.3);d=(x+side*4.4,15.5,9.9)
  mesh('StandingSeamRoof',[a,b,c,d],[(0,1,2,3)],'roof')
  beam('GableEdge',a,b,.13,'white')
  for t in range(13):beam('RoofSeam',(a[0],1.5+t*1.16,a[2]+.03),(b[0],1.5+t*1.16,b[2]+.03),.026,'white')
 mesh('TriangularGlass',[(x-3.6,1.85,7),(x+3.6,1.85,7),(x+3.6,1.85,9.8),(x,1.85,13.6),(x-3.6,1.85,9.8)],[(0,1,2,3,4)],'glasslight')
 for xx in [-2.6,-1.0,.7,2.5]:
  top=13.6-abs(xx)*1.05;box('GlassVertical',(x+xx,1.75,(7+top)/2),(.075,.1,top-7),'dark')
 for zz in [8.8,10.5]:box('GlassHorizontal',(x,1.74,zz),(7.1 if zz<10 else 5.5,.10,.08),'dark')
 box('BloomDoorRecess',(x,1.75,2.9),(6.6,.12,5.0),'dark')
 for xx in [-2.5,-1.5,-.5,.5,1.5,2.5]:box('WoodDoor',(x+xx,1.6,2.7),(.12,.15,4.5),'wood')
 box('BloomTransom',(x,1.52,5.9),(6.6,.08,1.0),'glass');box('BloomTransomFrame',(x,1.45,5.9),(.09,.12,1),'dark')
 box('BloomSign',(x+2.3,1.2,8.0),(2.0,.3,2),'wood');text('BLOOM',(x+2.3,.99,8.45),.39);text('& LOVE',(x+2.3,.99,7.95),.34)
 box('BloomFlowerbox',(x-1.7,1.2,7.0),(3.2,.6,.45),'wood')
 # Narrow blue shop, terrace lattice and striped side canopy.
 box('BlueBody',(.5,8,4.8),(6,12,9.6),'white');box('BlueShopFront',(.5,1.91,2.0),(5.5,.15,3.7),'blue')
 for xx in [-1,1.5]:window(xx,1.75,2.0,1.7,2.9)
 box('BlueAwning',(.5,1.2,4.2),(6.4,2,.25),'blue')
 for z in [4.1,4.25,4.4]:box('BlueAwningSeam',(.5,1.1,z),(6.4,1.8,.035),'stripe')
 for xx in [-1.3,.5,2.3]:window(xx,1.93,6.6,1.55,3.2)
 box('TerraceCornice',(.5,1.6,8.7),(6.5,.5,.6),'white')
 for i in range(22):
  a=(-2.5+i*.28,1.3,8.55);beam('TerraceLattice',a,(a[0]+.36,1.3,9),.035,'white');beam('TerraceLattice',a,(a[0]-.36,1.3,9),.035,'white')
 box('TerraceHedge',(.5,2.3,9.4),(5.7,1,.65),'grass')
 box('RearBrick',(-12,22,8),(17,12,16),'brick')
 for z in range(2,16):
  box('BrickMortar',(-12,15.94,z),(17,.02,.035),'cream')
  for xx in range(-20,-3):box('BrickMortar',(xx+(.5 if z%2 else 0),15.93,z+.5),(.025,.02,1),'cream')
 for x in [-17,-12,-7]:window(x,15.8,11,2,3)
 # Midrise buildings / skyline, visible above the foreground.
 for i,(x,y,w,d,h) in enumerate([(-26,25,12,17,29),(-18,45,15,15,32),(-1,51,9,10,37),(8,53,11,12,27),(19,60,10,12,30),(-36,46,12,17,36)]):
  box('CityTower'+str(i),(x,y,h/2),(w,d,h),'white' if i%2 else 'wall')
  for zz in range(3,h-1,3):
   for xx in range(int(x-w/2+1),int(x+w/2),2):window(xx,y-d/2-.05,zz,1.3,1.9)
  box('TowerRoof',(x,y,h+.25),(w+.3,d+.3,.5),'white')
 # Pink roadside billboard, park stairs and fence.
 for y in [-9,-3]:beam('BillboardSupport',(19,y,.1),(19,y,6.2),.13,'dark')
 box('BillboardFrame',(19,-6,5.8),(.35,10,5),'dark');box('BillboardPink',(18.79,-6,5.8),(.035,9.4,4.4),'pink')
 for i in range(7):box('ParkStep',(17+i*.35,6,.15+i*.15),(.4,4,.15+i*.3),'stone')
 for y in range(0,52,3):
  beam('CoastPost',(43,y,0),(43,y,1.2),.055,'dark');beam('CoastRail',(43,y,1.1),(43,y+3,1.1),.04,'dark')
 # Furniture in the reference foreground.
 for x in [-23,-9,2]:
  for j in range(5):box('BenchSlat',(x,-14.7+j*.13,.6),(2,.10,.09),'blue')
  for j in range(4):box('BenchBack',(x,-14.1,.8+j*.13),(2,.08,.08),'blue')
  for dx in [-.8,.8]:box('BenchLeg',(x+dx,-14.4,.32),(.08,.5,.6),'dark')
 for x,y in [(-8,-17),(7,-16),(7,0),(15,8),(15,23),(15,38)]:
  beam('Streetlamp',(x,y,0),(x,y,5),.055,'dark');beam('StreetlampArm',(x,y,4.9),(x+.7,y,4.9),.05,'dark');sphere('StreetlampHead',(x+.8,y,4.85),(.25,.35,.12),'dark')
 box('RedTelephone',(6.5,6,1.7),(1.1,1.1,3.2),material('Red',(.65,.025,.035)));box('PhoneGlass',(6.5,5.43,1.9),(.78,.04,2.2),'glass')
 text('TELEPHONE',(6.5,5.4,3),.13)
 for x in [-22,-17]:box('CafePot',(x,1,.5),(.6,.6,.8),'wood')
def lighting():
 world=bpy.data.worlds.new('SunnyCoastalSky');sc.world=world;world.use_nodes=True;world.node_tree.nodes['Background'].inputs[0].default_value=(.48,.72,.91,1);world.node_tree.nodes['Background'].inputs[1].default_value=.65
 bpy.ops.object.light_add(type='SUN',location=(10,-20,30));o=bpy.context.object;o.name='REF_Sun';o.rotation_euler=(.5,-.45,-.4);o.data.energy=2.4;o.data.angle=.08
 bpy.ops.object.camera_add(location=tuple(v/1000 for v in CAMERA_MM));c=bpy.context.object;c.name='REF_Camera';c.rotation_euler=(Vector(tuple(v/1000 for v in TARGET_MM))-c.location).to_track_quat('-Z','Y').to_euler();c.data.type='PERSP';c.data.lens=43;sc.camera=c
 sc.render.engine='CYCLES';sc.cycles.samples=32;sc.cycles.use_denoising=True;sc.render.resolution_x=1500;sc.render.resolution_y=1000;sc.render.resolution_percentage=100
 sc.view_settings.view_transform='Standard';sc.view_settings.look='Medium High Contrast' if 'Medium High Contrast' in [] else 'None';sc.view_settings.exposure=0;sc.render.image_settings.file_format='PNG'
base();lighting()
if '--full' in sys.argv:
 import vegetation
 from types import SimpleNamespace
 vegetation.build(SimpleNamespace(box=box,sphere=sphere,beam=beam,mesh=mesh,material=material))
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT,'ReferenceCity.blend'))
sc.render.filepath=os.path.join(OUT,'reference-view.png');bpy.ops.render.render(write_still=True)
print('HEADLESS '+json.dumps({'objects':len(sc.objects),'blend':bpy.data.filepath}))
