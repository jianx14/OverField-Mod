"""Deterministic exterior coastal town. Run in Blender; design constants in spec.py."""
import bpy, bmesh, math, os, sys, json, random
from mathutils import Vector
ROOT=r'C:\Users\86156\Desktop\工具\mod'
sys.path.insert(0,os.path.join(ROOT,'tools','CoastalCity'))
from spec import *
OUT=os.path.join(ROOT,'artifacts','coastal-city');os.makedirs(OUT,exist_ok=True)
random.seed(42)
bpy.ops.wm.read_factory_settings(use_empty=True)
sc=bpy.context.scene;sc.unit_settings.system='METRIC';sc.unit_settings.scale_length=1
col=bpy.data.collections.new('CoastalCity');sc.collection.children.link(col)
PALETTE={'cream':(.82,.72,.53),'peach':(.72,.36,.25),'sage':(.40,.55,.43),'blue':(.32,.49,.59),'terracotta':(.43,.16,.10),'slate':(.15,.22,.27),'stone':(.65,.63,.54),'paving':(.48,.48,.43),'road':(.085,.105,.12),'white':(.90,.85,.70),'glass':(.065,.20,.26),'wood':(.27,.14,.07),'metal':(.08,.13,.14),'grass':(.25,.39,.20),'leaf':(.16,.34,.18),'leaflight':(.34,.49,.22),'water':(.08,.40,.52),'sand':(.66,.56,.37),'red':(.62,.17,.12),'gold':(.80,.55,.16),'flower':(.76,.39,.47)}
M={}
for n,c in PALETTE.items():
 m=bpy.data.materials.new(n);m.diffuse_color=(*c,1);m.use_nodes=True
 p=m.node_tree.nodes.get('Principled BSDF');p.inputs['Base Color'].default_value=(*c,1);p.inputs['Roughness'].default_value=.8
 M[n]=m
# Region groups use material slots: spatial culling without thousands of GameObjects.
G={}; counts={}; semantic=[]
def append(name,verts,faces,mat,coll=False):
 cx=sum(p[0] for p in verts)/len(verts);cy=sum(p[1] for p in verts)/len(verts)
 key=(bool(coll),int(math.floor(cx/35)),int(math.floor(cy/35)))
 g=G.setdefault(key,[[],[],[],[]]);base=len(g[0]);g[0].extend(verts);g[1].extend([tuple(base+i for i in f) for f in faces])
 if mat not in g[3]:g[3].append(mat)
 g[2].extend([g[3].index(mat)]*len(faces));counts[name.split('_')[0]]=counts.get(name.split('_')[0],0)+1

def box(name,p,s,mat,coll=False,rz=0):
 x,y,z=p;a,b,c=[v/2 for v in s];co,si=math.cos(rz),math.sin(rz)
 v=[(x+xx*co-yy*si,y+xx*si+yy*co,z+zz) for xx,yy,zz in [(-a,-b,-c),(a,-b,-c),(a,b,-c),(-a,b,-c),(-a,-b,c),(a,-b,c),(a,b,c),(-a,b,c)]]
 append(name,v,[(0,3,2,1),(4,5,6,7),(0,1,5,4),(1,2,6,5),(2,3,7,6),(3,0,4,7)],mat,coll)

def cone(name,p,r1,r2,h,mat,coll=False,n=12):
 x,y,z=p;v=[(x+r*math.cos(i*2*math.pi/n),y+r*math.sin(i*2*math.pi/n),z+zz) for r,zz in [(r1,-h/2),(r2,h/2)] for i in range(n)]
 f=[tuple(reversed(range(n))),tuple(range(n,n*2))]+[(i,(i+1)%n,(i+1)%n+n,i+n) for i in range(n)]
 append(name,v,f,mat,coll)

def sphere(name,p,s,mat):
 bm=bmesh.new();bmesh.ops.create_icosphere(bm,subdivisions=1,radius=1);bm.verts.ensure_lookup_table();bm.verts.index_update()
 v=[(p[0]+a.co.x*s[0],p[1]+a.co.y*s[1],p[2]+a.co.z*s[2]) for a in bm.verts];f=[tuple(a.index for a in ff.verts) for ff in bm.faces];bm.free();append(name,v,f,mat)

def tube(name,x,y,z,ro,ri,h,mat,coll=True,n=32):
 v=[(x+r*math.cos(i*math.tau/n),y+r*math.sin(i*math.tau/n),z+zz) for r,zz in [(ro,0),(ro,h),(ri,h),(ri,0)] for i in range(n)]
 f=[]
 for j in range(4):
  for i in range(n):f.append((j*n+i,j*n+(i+1)%n,((j+1)%4)*n+(i+1)%n,((j+1)%4)*n+i))
 append(name,v,f,mat,coll)

def roof(name,x,y,w,d,h,mat,z):
 v=[(x-w/2,y-d/2,z),(x+w/2,y-d/2,z),(x+w/2,y+d/2,z),(x-w/2,y+d/2,z),(x-w/2,y,z+h),(x+w/2,y,z+h)]
 append(name,v,[(0,3,2,1),(0,1,5,4),(3,4,5,2),(0,4,3),(1,2,5)],mat)

def label(text,p,size=.6):
 cu=bpy.data.curves.new('Sign','FONT');cu.body=text;cu.align_x='CENTER';cu.align_y='CENTER';cu.size=size;cu.space_character=1.15;cu.extrude=.009
 ob=bpy.data.objects.new('Sign',cu);col.objects.link(ob);ob.location=p;ob.rotation_euler=(math.pi/2,0,0)
 ev=ob.evaluated_get(bpy.context.evaluated_depsgraph_get());me=ev.to_mesh()
 # Evaluated FONT caps have split seam vertices. Index shared positions while emitting text.
 vv=[];lookup={};remap={}
 for v in me.vertices:
  key=tuple(round(float(c),6) for c in v.co)
  if key not in lookup:lookup[key]=len(vv);vv.append((ob.matrix_world@v.co)[:])
  remap[v.index]=lookup[key]
 ff=[tuple(remap[i] for i in f.vertices) for f in me.polygons]
 append('Letter',vv,ff,'white')
 ev.to_mesh_clear();bpy.data.objects.remove(ob,do_unlink=True);bpy.data.curves.remove(cu)

def tree(x,y,s=1):
 cone('Tree_trunk',(x,y,1.7*s),.24*s,.16*s,3.4*s,'wood',True,8)
 sphere('Tree_crown',(x,y,4.8*s),(2*s,2*s,2.1*s),'leaf')
 sphere('Tree_crown',(x-.6*s,y-.4*s,5.7*s),(1.7*s,1.7*s,1.8*s),'leaflight')

def bench(x,y,rz=0):
 box('Bench_seat',(x,y,.58),(2,.6,.16),'wood',True,rz)
 # Backrest follows seat orientation.
 dx,dy=-.29*math.sin(rz),.29*math.cos(rz)
 box('Bench_back',(x+dx,y+dy,1.05),(2,.12,.8),'wood',True,rz)
 for side in [-.7,.7]:box('Bench_leg',(x+side*math.cos(rz),y+side*math.sin(rz),.29),(.1,.38,.58),'metal',True,rz)

def lamp(x,y):
 cone('Lamp_post',(x,y,2.3),.09,.065,4.6,'metal',True,8)
 box('Lamp_arm',(x+.45,y,4.55),(1,.08,.08),'metal')
 box('Lamp_lantern',(x+.9,y,4.36),(.38,.38,.5),'gold')
 roof('Lamp_cap',x+.9,y,.55,.55,.16,'metal',4.61)

def planter(x,y):
 box('Planter',(x,y,.37),(2,1,.7),'stone',True)
 box('Planter_soil',(x,y,.75),(1.8,.8,.08),'wood')
 for j in range(5):sphere('Flower',(x-.7+j*.35,y,.95),(.3,.28,.25),'flower')

def building(t):
 name,x,y,w,d,h,fa,ro,rot=t;x/=1000;y/=1000;w/=1000;d/=1000;h/=1000
 semantic.append({'name':name,'center_blender':[x,y,h/2],'size_m':[w,d,h]})
 box('Building_'+name,(x,y,h/2),(w,d,h),fa,True)
 box('Foundation',(x,y,.3),(w+.35,d+.35,.6),'stone')
 floors=max(2,int(h/3))
 for z in [3*i for i in range(1,floors)]+[h-.2]:box('Cornice',(x,y,z),(w+.4,d+.4,.22),'white')
 roof('Roof',x,y,w+.9,d+1,2.4,ro,h)
 # Tile seams and ridge caps give readable roofs from above.
 box('Roof_ridge',(x,y,h+2.42),(w+1,.18,.2),ro)
 for xx in range(int(-w/2)+1,int(w/2),2):
  for side in [-1,1]:
   # Sloped strips parallel to roof fall.
   a=(d/2+.5);z=h+1.2
   # Tile hints along the eaves, kept light for runtime.
   box('Roof_tile',(x+xx,y+side*(d/2+.4),h+.1),(.08,.22,.2),'wood')
 # Chimney and rooftop vent.
 box('Chimney',(x+w*.27,y+d*.2,h+1.7),(.7,.7,2),'stone')
 box('Chimney_cap',(x+w*.27,y+d*.2,h+2.75),(.92,.92,.18),'slate')
 for floor in range(floors):
  zz=1.9+floor*2.8
  if zz+1>h-.3:continue
  for side in [-1,1]:
   for j in range(max(2,int(w/2.8))):
    xx=x-w/2+1.4+j*(w-2.8)/max(1,int(w/2.8)-1)
    yy=y+side*(d/2+.035)
    box('Window_trim',(xx,yy,zz),(1.35,.13,1.8),'white')
    box('Window_glass',(xx,yy+side*.08,zz),(1.08,.06,1.54),'glass')
    box('Window_mullion',(xx,yy+side*.12,zz),(.06,.04,1.55),'white')
    box('Window_sill',(xx,yy+side*.15,zz-.9),(1.55,.35,.14),'stone')
    if floor>0 and j%2==0:
     box('Balcony_floor',(xx,yy+side*.55,zz-.94),(1.9,1.1,.16),'stone')
     box('Balcony_rail',(xx,yy+side*1.04,zz-.35),(1.9,.07,.07),'metal')
     for k in range(6):box('Balcony_bar',(xx-.87+k*.35,yy+side*1.04,zz-.65),(.04,.04,.6),'metal')
  for side in [-1,1]:
   for yy in [-d*.25,d*.25]:
    box('SideWindow_trim',(x+side*(w/2+.025),y+yy,zz),(.12,1.5,1.8),'white')
    box('SideWindow_glass',(x+side*(w/2+.1),y+yy,zz),(.05,1.2,1.5),'glass')
 # Door and storefront: all facades face south, opening onto connected sidewalks.
 yf=y-d/2
 box('Door_frame',(x,yf-.16,1.4),(1.9,.2,2.8),'wood')
 box('Door_glass',(x,yf-.28,1.4),(1.5,.06,2.5),'glass')
 box('Door_handle',(x+.5,yf-.34,1.35),(.06,.06,.4),'gold')
 if not name.startswith('Home'):
  box('Sign_board',(x,yf-.24,3.45),(min(w-1,10),.24,1),'slate')
  label({'Cafe':'COAST & COFFEE','Grocery':'GREEN MARKET','Fashion':'ATELIER','Jewelry':'MOON & GEM','Townhall':'PORT AURELIA','WestHotel':'THE GRAND HOTEL','FishMarket':'FISH MARKET','SeasideInn':'SEASIDE INN'}.get(name,name.upper()),(x,yf-.38,3.43),.57)
  for j in range(12):box('Awning',(x-w*.42+(j+.5)*w*.84/12,yf-.85,2.95),(w*.84/12,1.5,.12),'white' if j%2 else ('red' if fa!='blue' else 'blue'))
  for xx in [-w*.32,w*.32]:
   box('Store_glass',(x+xx,yf-.13,1.45),(w*.22,.1,2.25),'glass')
  if name in ['Cafe','Grocery','Jewelry','Fashion']:planter(x-w/2+.8,yf-1.4)

# STAGE 1: city fabric and walkable district layout.
box('Terrain',(0,5,-.5),(140,120,1),'grass',True)
box('Sea',(0,-99,-.65),(230,90,.2),'water')
box('Quay',(0,-51,.04),(140,8,.08),'stone',True)
box('SeaWall',(0,-55,-1),(140,.7,2),'stone',True)
for x in [-36,36]:box('Road',(x,5,.015),(8,120,.03),'road',True)
for y in [-24,12,44]:box('Road',(0,y,.017),(140,8,.034),'road',True)
for y,h in [(-40,30),(39,52)]:box('Road',(0,y,.019),(8,h,.038),'road',True)
# District sidewalks leave kerbs low enough for the game's step height.
for t in BUILDINGS:
 _,x,y,w,d,*_=t
 box('Sidewalk',(x/1000,y/1000,.06),(w/1000+4,d/1000+4,.12),'paving',True)
box('Plaza',(0,5,.06),(58,12,.12),'stone',True)
box('CivicWalk',(0,19,.06),(26,6,.12),'stone',True)
for x in [-27,-18,-9,0,9,18,27]:box('Plaza_inlay',(x,5,.125),(.09,12,.009),'white')
for x in [-36,36]:
 for y in range(-51,64,6):box('Road_dash',(x,y,.04),(.14,2.5,.01),'white')
for y in [-24,12,44]:
 for x in range(-67,68,6):
  if any(abs(x-j)<6 for j in [-36,0,36]):continue
  box('Road_dash',(x,y,.045),(2.5,.14,.01),'white')
 # Zebra crossings at the two principal junctions.
 for x in [-36,36]:
  for j in range(7):box('Crosswalk',(x-3+j,y-6,.046),(.55,3,.012),'white')
for t in BUILDINGS:building(t)
# Central fountain, ring of seats, and civic clock tower.
cone('Fountain_base',(0,5,.2),3.6,3.6,.4,'stone',True,40)
cone('Fountain_water',(0,5,.43),3.15,3.15,.08,'water',False,40)
tube('Fountain_rim',0,5,.35,3.6,3.18,.45,'white')
cone('Fountain_column',(0,5,1.4),.55,.32,2,'stone',True,16)
cone('Fountain_bowl',(0,5,2.45),1.7,1.9,.32,'white',False,24)
cone('Fountain_water',(0,5,2.63),1.7,1.7,.07,'water',False,24)
cone('Fountain_finial',(0,5,3.1),.24,.08,.9,'gold',False,12)
for x in [-12,12]:
 for y in [2,8]:bench(x,y)
for x in [-22,22]:planter(x,5)
box('ClockTower',(0,30,15),(5,5,10),'cream',True)
box('ClockCornice',(0,30,19.8),(5.7,5.7,.4),'white')
roof('ClockRoof',0,30,6.3,6.3,3,'slate',20)
# Clock face is geometry; readable at close range.
box('ClockDial',(0,27.43,17.3),(2.2,.08,2.2),'white')
box('ClockHand',(0,27.36,17.55),(.1,.07,.8),'metal')
box('ClockHand',(.3,27.35,17.3),(.7,.07,.1),'metal')
for a in range(12):
 r=a*math.tau/12;box('ClockTick',(math.sin(r)*.85,27.35,17.3+math.cos(r)*.85),(.11,.05,.11),'metal')
# Park with a cross-shaped path, pond, gazebo and landscaping.
box('Park',(27,29,.07),(24,22,.14),'grass',True)
box('Park_path',(27,29,.15),(3,22,.08),'sand',True)
box('Park_path',(27,29,.16),(24,2.5,.08),'sand',True)
cone('Pond',(32,34,.19),3.6,3.6,.12,'water',False,28)
tube('Pond_rim',32,34,.14,3.9,3.6,.23,'stone')
cone('Gazebo_deck',(21,23,.25),3,3,.5,'wood',True,8)
for i in range(6):
 a=i*math.tau/6;cone('Gazebo_post',(21+2.5*math.cos(a),23+2.5*math.sin(a),1.9),.1,.1,3.1,'white',True,8)
cone('Gazebo_roof',(21,23,3.9),3.5,.3,1.4,'terracotta',False,8)
for p in [(18,35),(20,38),(36,22),(37,36),(31,21)]:tree(*p,.85)
for p in [(22,30),(32,26),(21,37)]:bench(*p)
# Street trees, lighting, bins and bollards.
for x in [-42,42]:
 for y in [-18,4,18,39,59]:tree(x,y,random.uniform(.8,1.1))
for x in [-62,-46,-30,-14,14,30,46,62]:
 tree(x,-48,.85);lamp(x,-53)
for x in [-30,30]:
 for y in [-22,10,42]:lamp(x,y)
for x in [-15,15,-55,55]:
 bench(x,-52)
 cone('Bin',(x+2,-52,.6),.3,.35,1.2,'metal',True,12)
for x in range(-68,69,4):
 # Quay railing, with a clear opening to the pier.
 if abs(x)<6:continue
 cone('Railpost',(x,-54.4,.65),.05,.05,1.3,'metal',True,8)
 if x<64 and abs(x+2)>6:box('Rail',(x+2,-54.4,1.2),(4,.06,.06),'metal',True)
# Pier is flat and accessible, protected by continuous guardrails.
box('Pier',(0,-66,-.06),(8,25,.12),'wood',True)
for y in range(-78,-54,2):box('Pier_joint',(0,y,.008),(8,.045,.014),'slate')
for x in [-3.8,3.8]:
 box('Pier_rail',(x,-66,.95),(.09,24,.1),'white',True)
 for y in range(-78,-54,3):cone('Pier_post',(x,y,.5),.08,.08,1.1,'white',True,8)
box('Pier_end',(0,-78,.95),(7.6,.09,.1),'white',True)
# Seaside vendor and cafe terrace.
box('Stall_counter',(-9,-52,1),(3,1,.9),'wood',True)
for x in [-10.4,-7.6]:cone('Stall_post',(x,-52,1.6),.06,.06,3.2,'white',True,8)
roof('Stall_roof',-9,-52,3.8,2.8,.8,'red',3)
label('SEA MARKET',(-9,-53.05,2.4),.35)
for x in [-10,-9,-8]:sphere('Stall_goods',(x,-52,1.65),(.28,.25,.17),'gold')
for x,y in [(-29,-19),(-17,-19),(-50,-49),(24,-49)]:
 cone('Cafe_table',(x,y,.78),.65,.65,.09,'wood',True,16)
 cone('Cafe_tableleg',(x,y,.4),.07,.07,.8,'metal',True,8)
 for dx in [-1,1]:
  box('Chair_seat',(x+dx,y,.45),(.5,.5,.08),'wood',True)
  box('Chair_back',(x+dx,y+.2,.75),(.5,.08,.6),'wood',True)
  for xx in [-.18,.18]:box('Chair_leg',(x+dx+xx,y,.22),(.06,.38,.44),'metal',True)
# Boundary vegetation signals the edge; collision walls stop falls off the map.
for x in range(-68,69,7):
 tree(x,63,1.1)
box('Boundary',(0,64.7,.7),(140,.4,1.4),'stone',True)
for x in [-69.7,69.7]:box('Boundary',(x,5,.7),(.4,120,1.4),'stone',True)
# Lighthouse landmark on quay; stacked tapered octagonal bands.
for j in range(6):cone('Lighthouse',(-63,-49,.9+j*1.5),2-j*.12,2-(j+1)*.12,1.5,'white' if j%2 else 'red',True,16)
cone('Lighthouse_gallery',(-63,-49,9.5),2.3,2.3,.25,'slate',False,16)
cone('Lighthouse_lantern',(-63,-49,10.3),1.3,1.3,1.4,'glass',False,12)
cone('Lighthouse_roof',(-63,-49,11.4),1.9,.15,1.1,'slate',False,16)
# Material and mesh assembly.
for (coll,tx,ty),(v,f,mi,mats) in G.items():
 me=bpy.data.meshes.new('TownMesh');me.from_pydata(v,[],f);me.update()
 for m in mats:me.materials.append(M[m])
 for p,i in zip(me.polygons,mi):p.material_index=i
 ob=bpy.data.objects.new(('COL_' if coll else 'DEC_')+f'CC_{tx}_{ty}',me);col.objects.link(ob)
 ob['collision']=coll;ob['district_tile_m']=35
for name,position,npcid in ANCHORS:
 ob=bpy.data.objects.new('ANCHOR_'+name,None);ob.location=(position[0],position[2],position[1]);col.objects.link(ob)
for name,pos in [('AxisProbe_x',(1,0,0)),('AxisProbe_y',(0,1,0)),('AxisProbe_z',(0,0,1))]:
 ob=bpy.data.objects.new(name,None);ob.location=pos;col.objects.link(ob)
layout={'map_id':'coastal_city','version':'COAST.001','units':'metres','blender_axes':'X east, Y north, Z up','unity_axes':'X east,Y up,Z north','anchors':[{'name':n,'position':p,'npc_id':i} for n,p,i in ANCHORS],'buildings':semantic,'counts':counts,'mesh_objects':len(G),'triangles':sum(len(p.vertices)-2 for o in col.objects if o.type=='MESH' for p in o.data.polygons),'limits':{'max_renderers':150,'max_triangles':200000},'scope':'Walkable exterior town, no interiors, no traffic simulation, static water'}
with open(os.path.join(OUT,'layout.json'),'w',encoding='utf-8') as fp:json.dump(layout,fp,ensure_ascii=False,indent=2)
sc['map_id']='coastal_city';sc['map_version']='COAST.001';sc['source_spec']='tools/CoastalCity/spec.py'
# Render-only presentation collection, not selected for FBX export.
pc=bpy.data.collections.new('Presentation');sc.collection.children.link(pc)
def light(name,typ,p,energy,size=1):
 d=bpy.data.lights.new(name,typ);d.energy=energy
 if typ=='AREA':d.shape='DISK';d.size=size
 o=bpy.data.objects.new(name,d);pc.objects.link(o);o.location=p;return o
sun=light('PreviewSun','SUN',(30,-60,80),2);sun.rotation_euler=(math.radians(28),math.radians(-20),math.radians(-28));sun.data.angle=.12
sc.world=bpy.data.worlds.new('CoastalSky');sc.world.use_nodes=True
sc.world.node_tree.nodes['Background'].inputs['Color'].default_value=(.65,.77,.85,1)
sc.world.node_tree.nodes['Background'].inputs['Strength'].default_value=.35
camd=bpy.data.cameras.new('Overview');cam=bpy.data.objects.new('Overview',camd);pc.objects.link(cam);sc.camera=cam
cam.location=(155,-190,155);cam.rotation_euler=(Vector((0,-5,0))-cam.location).to_track_quat('-Z','Y').to_euler();camd.type='ORTHO';camd.ortho_scale=218;camd.lens=38;camd.clip_end=1000
sc.render.engine='CYCLES';sc.cycles.samples=32;sc.cycles.use_denoising=True
sc.render.resolution_x=1600;sc.render.resolution_y=1200;sc.render.resolution_percentage=100
sc.view_settings.view_transform='AgX';sc.render.image_settings.file_format='PNG'
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT,'CoastalCity.blend'))
print('CITY_RESULT '+json.dumps(layout,ensure_ascii=False))
