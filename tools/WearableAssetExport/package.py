import json,hashlib,zipfile,csv,collections
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]/'artifacts/wearable-export-20261210'
results=json.loads((ROOT/'results.json').read_text(encoding='utf-8-sig'));validation=json.loads((ROOT/'validation.json').read_text(encoding='utf-8'));textures=json.loads((ROOT/'texture-validation.json').read_text(encoding='utf-8'));audit=json.loads((ROOT/'manifest-audit.json').read_text(encoding='utf-8'))
ok=[r for r in results if r['status']=='ok'];issues=[r for r in results if r['status']!='ok']
hair=[dict(file=r['file'],hair_meshes=[n for n in r.get('geometry_names',[]) if 'hair' in n.lower()]) for r in validation if any('hair' in n.lower() for n in r.get('geometry_names',[]))]
hair_report=dict(models_with_actual_hair_meshes=len(hair),actual_hair_meshes=sum(len(r['hair_meshes']) for r in hair),independent_hair_roots=[r['file'] for r in ok if 'hair' in r['gameObject'].lower()],evidence=hair,explanation='按FBX实际Geometry名字识别hair；大部分hair原本属于Skin_body根，保留该原始层级，帽子hat不作为hair证据。')
(ROOT/'hair-coverage.json').write_text(json.dumps(hair_report,ensure_ascii=False,indent=2),encoding='utf-8')
if any(r['status']!='ok' for r in validation+textures):raise RuntimeError('Validation failures')
if len(ok)!=len(validation) or {r['file'] for r in ok}!={r['file'] for r in validation}:raise RuntimeError('Result/FBX validation coverage mismatch')
if {r['name'] for r in results}!={r['name'] for r in json.loads((ROOT/'model-map.json').read_text(encoding='utf-8'))}:raise RuntimeError('Unprocessed candidate source')
if any(r['status'] not in ['ok','empty','empty_geometry','rejected_invalid_source_skin'] for r in results):raise RuntimeError('Unresolved export issue')
summary=dict(manifest=audit['latest'],candidate_bundles=audit['selected'],verified_bundles=len(json.loads((ROOT/'bundle-verification.json').read_text(encoding='utf-8'))),exported_roots=len(ok),skinned_roots=sum(r['skinning']=='skinned' for r in ok),rigid_roots=sum(r['skinning']=='rigid' for r in ok),meshes=sum(r['meshes'] for r in ok),vertices=sum(r['vertices'] for r in ok),triangles=sum(r['triangles'] for r in ok),weighted_vertices=sum(r['weightedVertices'] for r in ok),fbx_passed=len(validation),png_decoded=len(textures),issues=issues,omitted_lower_lod_bundles=len(audit['excluded_lod']),fallback=audit['fallback'])
(ROOT/'summary.json').write_text(json.dumps(summary,ensure_ascii=False,indent=2),encoding='utf-8')
with (ROOT/'models.csv').open('w',encoding='utf-8-sig',newline='') as f:
 cols=['name','gameObject','file','skinning','meshes','vertices','triangles','uniqueBones','weightedVertices','textures','dependencyRoot'];w=csv.DictWriter(f,cols,extrasaction='ignore');w.writeheader();w.writerows(ok)
readme=f'''# 换装资源导出 2026-12-10

来源：官方当前清单 {audit['latest']}。只读取本地游戏文件，忽略5018特殊清单。全部{audit['selected']}个候选主bundle及递归依赖按size、MD5、CRC32核验；旧版fallback：{len(audit['fallback'])}。

交付 {len(ok)} 个原始root FBX，其中{summary['skinned_roots']}个有有效蒙皮，{summary['rigid_roots']}个为刚性件。FBX全部{len(validation)}个通过结构/几何/贴图引用/骨骼与skin cluster验证，{len(textures)}张PNG实际解码通过。

每个模型独立目录包含FBX、PNG、skeleton.json、model-info.json。保持原始root分件，不拼装身体/头发/帽子/挂件。fashion含服装及其hair/hat/pend/body根；character包含基础角色的hair/body等根；hat、pend为独立配饰，weapon、umbrella为可携装备。models.csv可按gameObject中的hair/body/hat/pend筛选。头发通常作为原始Skin_body层级中的独立hair mesh保存，例如Fas_01_hair、Fashion_02_hair_braid；可按hair-coverage.json定位实际hair几何（共{len(hair)}个FBX，{hair_report['actual_hair_meshes']}个明确hair mesh），hat不算头发证据。prefab-catalog.json另外提供1148个官方换装prefab到最高细节源的反查。FBX可导入Blender、Unity等软件，贴图须与FBX保持相对路径。骨骼沿用源游戏命名及bind pose，换装时应按同名骨骼映射到目标角色；不自动替用户重新蒙皮。

最高细节：保留无_lod后缀的skin资源，省略{summary['omitted_lower_lod_bundles']}个低LOD bundle。allNodes始终为true，保留完整原始层级。有效权重才开启skins；检查每个有效boneIndices与weights及归一化。刚性件仍保留源层级，未凭空创建权重。prefab无geometry时追踪依赖中的实际模型根，记录dependencyRoot。

来源映射见model-map.json；来源核验见bundle-verification.json；排除LOD与fallback见manifest-audit.json；逐模型检查见validation.json、texture-validation.json。导出完整性/非几何候选说明见summary.json中的issues，不能将空候选称为成功模型。

ZIP为独立分包，不是分卷压缩；全部解压到同一个目录即可。每包低于约1GiB，sha256sums.txt用于核对。游戏专用shader效果、布料物理与动画控制器不转换为通用FBX材质；交付静态绑定姿态及原始蒙皮。
'''
rig_evidence=json.loads((ROOT/'rejected-source-rig.json').read_text(encoding='utf-8'))
readme+='\n## 已报告的额外装备异常\n\n核心fashion/character/hat/pend没有导出失败。植物伞5个源/root绑定异常被拒绝，未混入模型目录或ZIP；这5项是4个唯一root在2个源bundle中的记录。每项1320条正权重的bone index越界，源中确有已绑定骨骼，因此未删除真实骨骼转成rigid。具体如下：\n\n'
for r in rig_evidence:readme+=f"- {r['source']} / {r['root']}: sourceAssignedBones={r['sourceAssignedBones']}; invalidBoneIndices=1320。\n"
readme+='\n完整原始失败历史保存在raw-export-results.json，源骨架证据在rejected-source-rig.json。character通用包无几何root；三个weapon_cars场景包（含horse）不属于可穿戴范围，排除记录见excluded-nonwearable-scene-sources.json。\n'
(ROOT/'README.md').write_text(readme,encoding='utf-8')
files=sorted(p for p in (ROOT/'models').rglob('*') if p.is_file())
inventory=[]
for p in files:
 inventory.append(dict(file=p.relative_to(ROOT).as_posix(),bytes=p.stat().st_size,sha256=hashlib.sha256(p.read_bytes()).hexdigest()))
(ROOT/'file-inventory.json').write_text(json.dumps(inventory,ensure_ascii=False,indent=2),encoding='utf-8')
docs=[p for p in ROOT.iterdir() if p.suffix in ['.json','.md','.csv'] and p.name not in ['archives.json']]
parts=[];part=[];size=0;threshold=900*1024*1024
for record in ok:
 group=sorted(p for p in (ROOT/record['file']).parent.rglob('*') if p.is_file());group_size=sum(p.stat().st_size for p in group)
 if part and size+group_size>threshold:parts.append(part);part=[];size=0
 if group_size>threshold:raise RuntimeError('Single model exceeds target archive size')
 part.extend(group);size+=group_size
if part:parts.append(part)
archives=[]
for i,group in enumerate(parts,1):
 path=ROOT.parent/f'game-wearables-20261210-part{i:02d}.zip'
 with zipfile.ZipFile(path,'w',zipfile.ZIP_DEFLATED,compresslevel=1) as z:
  for p in docs+group:z.write(p,p.relative_to(ROOT).as_posix())
 with zipfile.ZipFile(path) as z:
  bad=z.testzip()
  if bad:raise RuntimeError(bad)
 archives.append(dict(file=path.name,bytes=path.stat().st_size,sha256=hashlib.sha256(path.read_bytes()).hexdigest(),models_files=len(group)))
(ROOT/'archives.json').write_text(json.dumps(archives,indent=2),encoding='utf-8')
(ROOT/'sha256sums.txt').write_text(''.join(f"{a['sha256']}  {a['file']}\n" for a in archives),encoding='utf-8')
print(json.dumps(dict(summary=summary,archives=archives),ensure_ascii=False,indent=2))
