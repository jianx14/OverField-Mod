import bpy, bmesh, json, math, sys
from pathlib import Path
from mathutils import Vector
ROOT=Path(__file__).resolve().parents[2]; OUT=ROOT/'artifacts/memorial'; OUT.mkdir(parents=True,exist_ok=True)
bpy.ops.object.select_all(action='SELECT'); bpy.ops.object.delete(use_global=False)
sc=bpy.context.scene; sc.unit_settings.system='METRIC'; sc.unit_settings.scale_length=1
stone=bpy.data.materials.new('MemorialStone'); stone.diffuse_color=(.68,.70,.71,1); stone.use_nodes=True
bs=stone.node_tree.nodes.get('Principled BSDF'); bs.inputs['Base Color'].default_value=(.68,.70,.71,1); bs.inputs['Roughness'].default_value=.78
noise=stone.node_tree.nodes.new('ShaderNodeTexNoise'); noise.inputs['Scale'].default_value=145
bump=stone.node_tree.nodes.new('ShaderNodeBump'); bump.inputs['Strength'].default_value=.12; bump.inputs['Distance'].default_value=.001
stone.node_tree.links.new(noise.outputs['Fac'],bump.inputs['Height']); stone.node_tree.links.new(bump.outputs['Normal'],bs.inputs['Normal'])
face=bpy.data.materials.new('MemorialFace'); face.use_nodes=True; n=face.node_tree.nodes; n.clear(); tex=n.new('ShaderNodeTexImage'); tex.image=bpy.data.images.load(str(OUT/'MemorialFace.png')); em=n.new('ShaderNodeEmission'); em.inputs['Strength'].default_value=.85; output=n.new('ShaderNodeOutputMaterial'); face.node_tree.links.new(tex.outputs['Color'],em.inputs[0]); face.node_tree.links.new(em.outputs[0],output.inputs['Surface'])
black=bpy.data.materials.new('MemorialPanelEdge'); black.diffuse_color=(.008,.008,.009,1)
parts=[]
def solid(name,verts,mat,bevel=0):
    mesh=bpy.data.meshes.new(name); mesh.from_pydata(verts,[],[(0,3,2,1),(4,5,6,7),(0,1,5,4),(1,2,6,5),(2,3,7,6),(3,0,4,7)]); mesh.update()
    ob=bpy.data.objects.new(name,mesh); sc.collection.objects.link(ob); ob.data.materials.append(mat)
    bm=bmesh.new(); bm.from_mesh(mesh); bmesh.ops.recalc_face_normals(bm,faces=bm.faces); bm.to_mesh(mesh); bm.free()
    if bevel:
        mod=ob.modifiers.new('Stone edge rounding','BEVEL'); mod.width=bevel; mod.segments=3
        bpy.context.view_layer.objects.active=ob; bpy.ops.object.modifier_apply(modifier=mod.name)
    parts.append(ob); return ob

def box(name,w,d,z0,z1,mat,bevel):
    return solid(name,[(-w/2,-d/2,z0),(w/2,-d/2,z0),(w/2,d/2,z0),(-w/2,d/2,z0),(-w/2,-d/2,z1),(w/2,-d/2,z1),(w/2,d/2,z1),(-w/2,d/2,z1)],mat,bevel)
base=box('MemorialBase',1.95,.65,0,.18,stone,.018)
verts=[]
for z,w,shift in [(.18,1.65,0),(1.33,1.48,.08)]:
    verts +=[(-w/2,-.15+shift,z),(w/2,-.15+shift,z),(w/2,.15+shift,z),(-w/2,.15+shift,z)]
body=solid('MemorialStoneBody',verts,stone,.018)
def fy(z):return -.15+(z-.18)*(.08/1.15)
verts=[]
for offset in [-.006,-.018]:
    verts += [(-.69,fy(.34)+offset,.34),(.69,fy(.34)+offset,.34),(.69,fy(1.16)+offset,1.16),(-.69,fy(1.16)+offset,1.16)]
panel=solid('MemorialFace',verts,face,0)
# UV for the outward/front face only; all other faces sample the black corner.
uv=panel.data.uv_layers.new(name='UVMap')
for p in panel.data.polygons:
    for li in p.loop_indices:
        co=panel.data.vertices[panel.data.loops[li].vertex_index].co
        uv.data[li].uv=((co.x+.69)/1.38,(co.z-.34)/.82) if p.normal.y<-.5 else (.01,.01)
# Store exact exported geometry in Unity coordinates; preserve Blender triangle order under this proper rotation.
data={'parts':[],'units':'meters','unityAxes':{'width':'X','up':'Y','front':'+Z'},'expectedSize':[1.95,1.33,.65]}
for ob in parts:
    me=ob.data; me.calc_loop_triangles(); vs=[]; ns=[]; uvs=[]; tris=[]
    for tri in me.loop_triangles:
        for li in tri.loops:
            loop=me.loops[li]; co=me.vertices[loop.vertex_index].co; no=me.polygons[tri.polygon_index].normal
            vs.append({'x':co.x,'y':co.z,'z':-co.y}); ns.append({'x':no.x,'y':no.z,'z':-no.y}); q=me.uv_layers.active.data[li].uv if me.uv_layers.active else (0,0); uvs.append({'x':1-q[0] if ob==panel else q[0],'y':q[1]}); tris.append(len(tris))
    data['parts'].append({'name':ob.name,'vertices':vs,'normals':ns,'uv':uvs,'triangles':tris,'face':ob==panel})
(OUT/'geometry.json').write_text(json.dumps(data),encoding='utf-8')
bpy.ops.object.select_all(action='DESELECT')
for ob in parts:ob.select_set(True)
bpy.ops.export_scene.fbx(filepath=str(OUT/'memorial.fbx'),use_selection=True,axis_forward='-Z',axis_up='Y',apply_unit_scale=True,bake_space_transform=True,path_mode='COPY',embed_textures=True)
tex.image.pack()
# Studio preview, scene camera only, never part of model export.
world=sc.world or bpy.data.worlds.new('Studio');sc.world=world;world.color=(.15,.15,.15)
sc.render.engine='CYCLES';sc.cycles.samples=32
sc.render.resolution_x=1200;sc.render.resolution_y=1000;sc.render.resolution_percentage=100
sc.render.image_settings.file_format='PNG'
sc.view_settings.view_transform='Standard'
def aim(ob,p):ob.rotation_euler=(Vector(p)-ob.location).to_track_quat('-Z','Y').to_euler()
ld=bpy.data.lights.new('Key','AREA');lo=bpy.data.objects.new('Key',ld);sc.collection.objects.link(lo);lo.location=(-3,-4,6);ld.energy=550;ld.shape='DISK';ld.size=4;aim(lo,(0,0,.7))
camd=bpy.data.cameras.new('Preview');cam=bpy.data.objects.new('Preview',camd);sc.collection.objects.link(cam);sc.camera=cam;cam.location=(2.8,-4.8,2.35);aim(cam,(0,0,.64));camd.type='ORTHO';camd.ortho_scale=2.65
bpy.ops.wm.save_as_mainfile(filepath=str(OUT/'memorial.blend'))
sc.render.filepath=str(OUT/'preview.png');bpy.ops.render.render(write_still=True)
cam.location=(0,-5,1.1);aim(cam,(0,0,.665));camd.ortho_scale=2.4
sc.render.filepath=str(OUT/'preview-front.png');bpy.ops.render.render(write_still=True)
print('MEMORIAL_GEOMETRY_DONE',[(o.name,len(o.data.vertices),len(o.data.polygons)) for o in parts])
