"""Create a local download page and a small self-contained reviewed sample archive."""
import json,html,zipfile
from pathlib import Path
from PIL import Image,ImageDraw,ImageFont
root=Path(__file__).resolve().parents[2];out=root/'artifacts/asset-export-review-20261210'
font=ImageFont.truetype('C:/Windows/Fonts/msyh.ttc',22)
canvas=Image.new('RGB',(1200,1280),'#eeeeee');d=ImageDraw.Draw(canvas)
for i,(key,label) in enumerate([('clothing','服装与头发（原始绑定姿态）'),('hat','帽子'),('chair','家具：椅子'),('tent','家具：帐篷')]):
 im=Image.open(out/(key+'.png')).convert('RGB');x=(i%2)*600;y=(i//2)*640;canvas.paste(im,(x,y));d.text((x+16,y+602),label,font=font,fill='#222222')
canvas.save(out/'preview.jpg',quality=92)
bl=json.loads((out/'blender-import-samples.json').read_text(encoding='utf-8'))
assert all(x['status']=='pass' for x in bl['results'])
sample=root/'artifacts/game-models-reviewed-sample-20261210.zip'
with zipfile.ZipFile(sample,'w',zipfile.ZIP_DEFLATED,compresslevel=3) as z:
 for row in bl['results']:
  folder=Path(row['file']).parent
  for f in folder.rglob('*'):
   if f.is_file():z.write(f,'samples/'+row['kind']+'/'+f.relative_to(folder).as_posix())
 z.write(out/'blender-import-samples.json','blender-import-samples.json')
 z.writestr('README.txt','本包含服装、帽子、独立头发、椅子、帐篷和带蒙皮家具6个模型样本。FBX和PNG请保持相对位置。使用Blender 4.3.2实测导入：服装49骨、帽子6骨、头发15骨，带蒙皮样本骨骼变形通过；椅子和帐篷无源骨骼。贴图引用通过。游戏shader、布料物理、交互脚本不含在FBX中。原始绑定姿态未与其他角色自动适配。')
with zipfile.ZipFile(sample) as z:assert z.testzip() is None
import sys
if '--samples-only' in sys.argv:
 print(json.dumps({'sample':str(sample),'bytes':sample.stat().st_size}));sys.exit(0)
sections=[];allpacks=[]
for name,dirname,packfile,countkey in [('换装、头发与饰品','wearable-export-20261210','archives.json','exported_roots'),('家具','furniture-export-20261210','packages.json','exported_models')]:
 folder=root/'artifacts'/dirname;summary=json.loads((folder/'summary.json').read_text(encoding='utf-8-sig'));packs=json.loads((folder/packfile).read_text(encoding='utf-8-sig'))
 items=[]
 for p in packs:
  target=root/'artifacts'/p['file'];assert target.is_file();size=target.stat().st_size;assert size==p.get('bytes',p.get('size'))
  items.append(f'<li><a href="../{html.escape(p["file"])}">{html.escape(p["file"])}</a> — {size/1024**2:.1f} MiB<br><small>SHA256: {p["sha256"]}</small></li>');allpacks.append(p)
 sections.append(f'<h2>{name}：{summary[countkey]} 份FBX</h2><ul>'+''.join(items)+f'</ul><p><a href="../{dirname}/models.csv">模型清单 CSV</a> · <a href="../{dirname}/README.md">使用说明</a> · <a href="../{dirname}/summary.json">完整统计与异常记录</a></p>')
page='''<!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>游戏换装与家具模型导出</title><style>body{max-width:1000px;margin:40px auto;padding:0 24px;font:17px/1.7 system-ui;color:#202938}a{color:#2454bf}li{margin:12px 0}small{word-break:break-all;color:#667}img{max-width:100%}h1{font-size:30px}h2{margin-top:36px}</style><h1>游戏换装与家具模型导出</h1><p>各ZIP均为独立压缩包，每个模型的FBX、PNG贴图与骨骼层级记录保持同包。可按需下载，或将同类全部包解压到同一目录。保留原始骨骼和有效蒙皮；换装仍需按同名骨骼映射到目标角色。游戏专用shader、物理和交互脚本不包含在FBX中。</p><p><a href="../game-models-reviewed-sample-20261210.zip">6个已在Blender实测的样本包</a> · <a href="blender-import-samples.json">Blender导入和变形测试记录</a></p>'''+''.join(sections)+'<h2>样本预览</h2><p>Blender Workbench结构预览；材质效果不代表游戏内渲染。</p><img src="preview.jpg" alt="服装、帽子和家具样本"><p>采用官方manifest 2026-11-25-19-54-41。本页和导出包位于同一artifacts目录下，请保留目录结构。</p></html>'
from html.parser import HTMLParser
class LinkCheck(HTMLParser):
 def handle_starttag(self,tag,attrs):
  for k,v in attrs:
   if k in ('href','src'):
    assert (out/v).resolve().is_file(),f'Missing linked file: {v}'
LinkCheck().feed(page)
(out/'downloads.html').write_text(page,encoding='utf-8')
(out/'delivery.json').write_text(json.dumps({'archives':allpacks,'sample':str(sample),'index':str(out/'downloads.html')},ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps({'archive_count':len(allpacks),'sample_bytes':sample.stat().st_size,'index':str(out/'downloads.html')},ensure_ascii=False))
