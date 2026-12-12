import json,zipfile,hashlib
from pathlib import Path
r=Path(__file__).resolve().parents[2]/'artifacts/furniture-export-20261210'
v=json.loads((r/'png-validation.json').read_text(encoding='utf-8-sig'))
if v['failures']:raise SystemExit('PNG decode errors')
packs=json.loads((r/'packages.json').read_text())
for row in packs:
 p=r.parent/row['file']
 with zipfile.ZipFile(p,'a',zipfile.ZIP_DEFLATED,compresslevel=5) as z:z.write(r/'png-validation.json','png-validation.json')
 with zipfile.ZipFile(p) as z:
  bad=z.testzip()
  if bad:raise ValueError(bad)
 row['size']=p.stat().st_size;row['sha256']=hashlib.sha256(p.read_bytes()).hexdigest();row['zip_crc_test']='passed'
(r/'packages.json').write_text(json.dumps(packs,indent=2),encoding='utf-8')
(r/'SHA256SUMS.txt').write_text(''.join(x['sha256']+'  '+x['file']+'\n' for x in packs),encoding='utf-8')
print(json.dumps({'png_validation':v,'packages':packs},ensure_ascii=False,indent=2))
