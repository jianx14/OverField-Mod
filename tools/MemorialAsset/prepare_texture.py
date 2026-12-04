from PIL import Image
from pathlib import Path
import json
root=Path(__file__).resolve().parents[2]
out=root/'artifacts/memorial'; out.mkdir(parents=True,exist_ok=True)
src=Path(r'C:\Users\86156\.dsh\attachments\v1\objects\a7\a731c8d97555d978744dfdf93eea9eb6d6220d41f275375fc1ac9125f0f68176')
im=Image.open(src).convert('RGB'); im.save(out/'user-image.png')
# Panel physical aspect 1.38 / .82; fit entire image inside with black borders.
w,h=2048,1216
canvas=Image.new('RGB',(w,h),'black'); scale=min((w-100)/im.width,(h*.93)/im.height); im=im.resize((round(im.width*scale),round(im.height*scale)),Image.Resampling.LANCZOS)
x,y=(w-im.width)//2,(h-im.height)//2
canvas.paste(im,(x,y)); canvas.save(out/'MemorialFace.png')
(out/'texture-evidence.json').write_text(json.dumps({'sourceSize':Image.open(src).size,'panelTexture':[w,h],'containedImageSize':im.size,'imageRect':[x,y,x+im.width,y+im.height],'crop':False,'addedText':False},indent=2),encoding='utf-8')
print(out)
