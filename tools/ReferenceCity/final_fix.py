import bpy,math,os,sys
from mathutils import Vector
ROOT=r'C:\Users\86156\Desktop\工具\mod';sys.path.insert(0,ROOT+r'\tools\ReferenceCity');p=ROOT+r'\tools\ReferenceCity\build.py';s=open(p,encoding='utf8').read();s=s[s.index('M={}'):s.index('base();lighting()')];sc=bpy.context.scene;exec(compile(s,p,'exec'));M.update({m.name:m for m in bpy.data.materials})
for o in list(sc.objects):
 if any(o.name.startswith('REF_'+n) for n in ['RoadSolid','Curve','CurvedStreet']):bpy.data.objects.remove(o,do_unlink=True)
pts=[(11.5,-31),(11.5,16),(11.3,18),(10.7,20),(9,22.5),(7,25),(4.5,27),(2,28),(-6,30)];norm=[]
for i,p in enumerate(pts):
 a=Vector(pts[max(0,i-1)]);b=Vector(pts[min(len(pts)-1,i+1)]);d=(b-a).normalized();norm.append(Vector((-d.y,d.x)))
def ribbon(n,offset,width,z,mat):
 v=[]
 for p,no in zip(pts,norm):
  for off in [offset-width/2,offset+width/2]:v.append((p[0]+no.x*off,p[1]+no.y*off,z))
 return mesh(n,v,[(2*i,2*i+1,2*i+3,2*i+2) for i in range(len(pts)-1)],mat)
ribbon('ContinuousRoad',0,6.5,.16,'road')
for off in [-.12,.12]:ribbon('ContinuousYellow',off,.055,.17,'gold')
for off in [-3.34,3.34]:ribbon('ContinuousCurb',off,.18,.18,'white')
# remove earlier broken sign lettering and use front billboard surface geometry text.
for o in list(sc.objects):
 if any(k in o.name for k in ['SUMMER','SAKURA SODA','FRESH & SWEET','BillboardHeading']):bpy.data.objects.remove(o,do_unlink=True)
a=math.radians(-40)
for body,z,size in [('SUMMER',6.6,.65),('SAKURA SODA',5.6,.48),('FRESH & SWEET',4.9,.28)]:
 t=text(body,(0,0,0),size);t.rotation_euler=(math.pi/2,0,a-math.pi/2);t.location=(19-.45*math.cos(a),-6-.45*math.sin(a),z)
# Ensure flat geometry doesn't cast polygon seams onto road.
for o in sc.objects:
 if o.type=='MESH' and ('Road' in o.name or 'Street' in o.name):o.visible_shadow=False
bpy.ops.wm.save_as_mainfile(filepath=ROOT+r'\artifacts\reference-city\ReferenceCity.blend')
