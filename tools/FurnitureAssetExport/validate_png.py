from pathlib import Path
from PIL import Image
import json
r=Path(__file__).resolve().parents[2]/'artifacts/furniture-export-20261210'
files=list((r/'models').rglob('*.png'));bad=[];pixels=0
for p in files:
 try:
  with Image.open(p) as im:
   im.load();pixels+=im.width*im.height
 except Exception as e:bad.append({'file':p.relative_to(r).as_posix(),'error':str(e)})
result={'png_files':len(files),'decoded':len(files)-len(bad),'total_pixels':pixels,'failures':bad}
(r/'png-validation.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(result,ensure_ascii=False))
if bad:raise SystemExit(1)
