import json,hashlib,zipfile,csv
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]/'artifacts/furniture-export-20261210'
rows=json.loads((ROOT/'results.json').read_text(encoding='utf-8-sig'));valid=json.loads((ROOT/'validation.json').read_text(encoding='utf-8-sig'))
verified=json.loads((ROOT/'bundle-verification.json').read_text(encoding='utf-8-sig'))
oks=[r for r in rows if r['status']=='ok'];bad=[r for r in rows if r['status']=='failed'];empty=[r for r in rows if r['status']=='empty'];missing=[r for r in rows if r['status']=='missing']
summary={'manifest':'2026-11-25-19-54-41','exported_models':len(oks),'rigged_models':sum(r['skinning']=='skinned' for r in oks),'rigid_models':sum(r['skinning']=='rigid' for r in oks),'vertices':sum(r['vertices'] for r in oks),'triangles':sum(r['triangles'] for r in oks),'fbx_validation_passed':sum(v['status']=='ok' for v in valid),'fbx_validation_failed':[v for v in valid if v['status']!='ok'],'failed_exports':bad,'no_source_geometry':[r for r in rows if r['status']=='no_source_geometry'],'non_geometry_candidates':empty,'missing_candidates':missing,'missing_bundles':[v for v in verified if not v['path']],'verified_bundles':sum(bool(v['path']) for v in verified),'source_unbound_skin_renderers':[r for r in oks if r.get('sourceHasSkin') and r.get('unusedRigidWeights',0)>0],'dependency_geometry_fallbacks':[r for r in oks if r['dependencyGeometryFallback']]}
(ROOT/'summary.json').write_text(json.dumps(summary,ensure_ascii=False,indent=2),encoding='utf-8')
with (ROOT/'models.csv').open('w',encoding='utf-8-sig',newline='') as f:
 w=csv.DictWriter(f,fieldnames=list(dict.fromkeys(k for row in oks for k in row)));w.writeheader();w.writerows(oks)
readme=f'''# 家具模型导出 2026-12-10

来源：官方 manifest 2026-11-25-19-54-41。5018 manifest 修改配置并新增肖像资源，未采用。

共导出 {len(oks)} 个原始 GameObject root，含 {summary['rigged_models']} 个有权重模型、{summary['rigid_models']} 个刚性模型；FBX 验证通过 {summary['fbx_validation_passed']}，失败 {len(summary['fbx_validation_failed'])}；导出异常 {len(bad)}。

每个模型目录含 FBX、PNG、skeleton.json（原始完整转换层级及本地变换）、model-info.json。FBX 使用 allNodes=true，skins 仅在存在有效权重时启用；未强加骨骼给刚性家具。保留原始坐标与层级，未进行重拓扑或烘焙动画。不包含游戏 shader 或交互脚本。

原始 SkinnedMeshRenderer 若 m_Bones 数组本来为空，其孤立权重不构成有效蒙皮，会按刚性几何导出并保留层级；source-rig.json 记录 assignedBones/resolvedBones，model-info.json 记录 unusedRigidWeights。源骨骼真实存在的模型保持完整绑定，未生成虚构骨骼。

来源 bundle 共校验 {len(verified)} 个：{summary['verified_bundles']} 通过 size+MD5+CRC32。缺失官方 PBStaticConfigure 是配置候选，不是家具几何；完整细节见 summary.json。非几何纹理/材质/动画共享 bundle 被记录为 empty，不能等同模型导出失败。Furniture_WindRoad 与 Furniture_WindRoad_High 的 Plane MeshRenderer 没有可解析的源 Mesh，记录为 no_source_geometry 并提供 renderer-diagnostics.json 和 source-hierarchy.json。Unity 内置 primitive Mesh 可能不在包内，因此这两项不提供伪造几何。

models.csv 提供全部模型路径、源 bundle、顶点、三角形、蒙皮、贴图统计；model-map.json 提供地址与依赖；bundle-verification.json 给出源文件散列证据。dependencyGeometryFallback 标识 prefab 无直接 renderer 时从实际依赖几何 root 导出。

分包均为独立 ZIP，以模型目录为单位，不拆分贴图。解压每包到同一目录即可。
'''
(ROOT/'README.md').write_text(readme,encoding='utf-8')
if summary['fbx_validation_failed']:raise SystemExit('Validation failed; package blocked')
expected={x['file'] for x in oks};checked={x['file'] for x in valid}
if len(oks)!=len(valid) or expected!=checked:raise SystemExit(f'Validation coverage mismatch: ok={len(oks)} validated={len(valid)} missing={expected-checked} extra={checked-expected}')
# Whole models stay together. Limit each archive to roughly 450 MiB of source files.
groups=[];current=[];size=0
for d in sorted((ROOT/'models').glob('*/*')):
 fs=[p for p in d.rglob('*') if p.is_file()];n=sum(p.stat().st_size for p in fs)
 if current and size+n>850*1024**2:groups.append(current);current=[];size=0
 current+=fs;size+=n
if current:groups.append(current)
reports=[p for p in ROOT.iterdir() if p.is_file() and p.suffix in ('.json','.csv','.md')]
packs=[]
for i,fs in enumerate(groups,1):
 target=ROOT.parent/f'game-furniture-20261210-part{i:02d}.zip'
 with zipfile.ZipFile(target,'w',zipfile.ZIP_DEFLATED,compresslevel=5) as z:
  for p in reports+fs:z.write(p,p.relative_to(ROOT).as_posix())
 with zipfile.ZipFile(target) as z:
  broken=z.testzip()
  if broken:raise ValueError(broken)
 packs.append({'file':target.name,'size':target.stat().st_size,'sha256':hashlib.sha256(target.read_bytes()).hexdigest(),'model_files':len(fs)})
(ROOT/'packages.json').write_text(json.dumps(packs,indent=2),encoding='utf-8')
print(json.dumps({'models':len(oks),'rigged':summary['rigged_models'],'failed':len(bad),'validation_passed':summary['fbx_validation_passed'],'packages':packs},ensure_ascii=False,indent=2))
