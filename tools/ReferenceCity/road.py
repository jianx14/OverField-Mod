import bpy,sys,os,math,random
from mathutils import Vector
ROOT=r'C:\Users\86156\Desktop\工具\mod';sys.path.insert(0,ROOT+r'\tools\ReferenceCity')
p=ROOT+r'\tools\ReferenceCity\build.py';s=open(p,encoding='utf8').read();s=s[s.index('M={}'):s.index('base();lighting()')];sc=bpy.context.scene;exec(compile(s,p,'exec'));M.update({m.name:m for m in bpy.data.materials})
# Form the narrow road bending behind the shops as in the image.
for o in list(sc.objects):
 if any(o.name.startswith('REF_'+n) for n in ['MainRoad','YellowLane','RearStreet','RearLane']):bpy.data.objects.remove(o,do_unlink=True)
 elif o.type=='MESH' and any(o.name.startswith('REF_'+n) for n in ['WestCurb','EastCurb']):
  cy=sum(v.co.y for v in o.data.vertices)/len(o.data.vertices)
  if cy>18:bpy.data.objects.remove(o,do_unlink=True)
pts=[(11.5,-31),(11.5,17),(10.7,20),(7,25),(2,28),(-6,30)]
for a,b in zip(pts,pts[1:]):
 dx,dy=b[0]-a[0],b[1]-a[1];length=math.hypot(dx,dy);nx,ny=-dy/length,dx/length
 mesh('CurvedStreet',[(a[0]+nx*3.25,a[1]+ny*3.25,.015),(a[0]-nx*3.25,a[1]-ny*3.25,.015),(b[0]-nx*3.25,b[1]-ny*3.25,.015),(b[0]+nx*3.25,b[1]+ny*3.25,.015)],[(0,1,2,3)],'road')
 for off in [-.12,.12]:
  q=box('CurveLane',((a[0]+b[0])/2+nx*off,(a[1]+b[1])/2+ny*off,.04),(.055,length+.1,.02),'gold');q.rotation_euler.z=-math.atan2(dx,dy)
 for off in [-3.35,3.35]:
  q=box('CurveCurb',((a[0]+b[0])/2+nx*off,(a[1]+b[1])/2+ny*off,.13),(.20,length,.24),'white');q.rotation_euler.z=-math.atan2(dx,dy)
# Cafe arched window caps and crossbars.
for x in [-19.2,-16,-12.8]:
 for i in range(14):
  t1=i*math.pi/14;t2=(i+1)*math.pi/14
  a=(x+math.cos(t1)*1.05,1.63,3.0+math.sin(t1)*.8);b=(x+math.cos(t2)*1.05,1.63,3.0+math.sin(t2)*.8);beam('CafeArch',a,b,.055,'white')
 box('CafeWindowCross',(x,1.59,2.4),(2,.06,.06),'white')
# Fill right side shop recess with machines/door accessories, reference's blue frontage.
for x in [-1.3,2.3]:
 box('ShopDisplayMachine',(x,1.14,.9),(.8,.55,1.6),'white');box('ShopMachinePanel',(x,.84,1.03),(.6,.025,.75),'glass');box('MachineBottom',(x,.81,.48),(.43,.04,.17),'dark')
# Replace displaced illustration primitives with a readable summer drink sign.
for o in list(sc.objects):
 if 'DrinkArt' in o.name or 'DrinkStraw' in o.name:bpy.data.objects.remove(o,do_unlink=True)
pivot=Vector((19,-6,0));a=math.radians(-40)
for body,local,z,size in [('SUMMER',-1.7,6.7,.62),('SAKURA SODA',-.3,5.5,.43),('FRESH & SWEET',1.0,4.7,.25)]:
 v=Vector((-.27,local,z));q=Vector((pivot.x+v.x*math.cos(a)-v.y*math.sin(a),pivot.y+v.x*math.sin(a)+v.y*math.cos(a),z));t=text(body,q,size);t.rotation_euler=(math.pi/2,0,math.pi/2+a)
sc.cycles.samples=64
bpy.ops.wm.save_as_mainfile(filepath=ROOT+r'\artifacts\reference-city\ReferenceCity.blend');sc.render.filepath=ROOT+r'\artifacts\reference-city\reference-view.png';bpy.ops.render.render(write_still=True)
