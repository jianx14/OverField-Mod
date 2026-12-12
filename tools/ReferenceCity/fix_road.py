import bpy,os,sys,math
from mathutils import Vector
ROOT=r'C:\Users\86156\Desktop\工具\mod';sys.path.insert(0,ROOT+r'\tools\ReferenceCity');p=ROOT+r'\tools\ReferenceCity\build.py';s=open(p,encoding='utf8').read();s=s[s.index('M={}'):s.index('base();lighting()')];sc=bpy.context.scene;exec(compile(s,p,'exec'));M.update({m.name:m for m in bpy.data.materials})
# box helper writes world coordinates into mesh; rotate about each segment's center.
for o in list(sc.objects):
 if any(o.name.startswith('REF_'+n) for n in ['CurvedStreet','CurveLane','CurveCurb']):bpy.data.objects.remove(o,do_unlink=True)
pts=[(11.5,-31),(11.5,17),(10.7,20),(7,25),(2,28),(-6,30)]
def oriented(n,c,size,ang,m):
 o=box(n,(0,0,0),size,m);o.location=c;o.rotation_euler.z=ang;return o
for a,b in zip(pts,pts[1:]):
 dx,dy=b[0]-a[0],b[1]-a[1];le=math.hypot(dx,dy);nx,ny=-dy/le,dx/le;ang=-math.atan2(dx,dy);mx,my=(a[0]+b[0])/2,(a[1]+b[1])/2
 oriented('RoadSolid',(mx,my,0),(6.5,le+.3,.18),ang,'road')
 for off in [-.12,.12]:oriented('RoadSolidLane',(mx+nx*off,my+ny*off,.102),(.055,le+.05,.018),ang,'gold')
 for off in [-3.35,3.35]:oriented('RoadSolidCurb',(mx+nx*off,my+ny*off,.14),(.18,le+.1,.26),ang,'white')
# Place the billboard title on the camera-facing side.
for o in list(sc.objects):
 if o.type=='FONT' and any(k in o.data.body for k in ['SUMMER','SAKURA SODA','FRESH & SWEET']):bpy.data.objects.remove(o,do_unlink=True)
a=math.radians(-40);pivot=Vector((19,-6,0))
for body,zz,size in [('SUMMER',6.5,.64),('SAKURA SODA',5.5,.47),('FRESH & SWEET',4.8,.28)]:
 local=Vector((-.31,0,zz));pos=(pivot.x+local.x*math.cos(a),pivot.y+local.x*math.sin(a),zz);t=text(body,pos,size);t.rotation_euler=(math.pi/2,0,-math.pi/2+a)
bpy.ops.wm.save_as_mainfile(filepath=ROOT+r'\artifacts\reference-city\ReferenceCity.blend')
sc.render.filepath=ROOT+r'\artifacts\reference-city\reference-view.png';bpy.ops.render.render(write_still=True)
