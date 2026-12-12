from pathlib import Path
import json,zipfile,hashlib
from html.parser import HTMLParser
root=Path(__file__).resolve().parents[2];out=root/'artifacts/voice-export-20261211'
import sys
if '--sample-only' in sys.argv:
 rows=json.loads((out/'results.json').read_text(encoding='utf-8-sig'));clips=[r for r in rows if r.get('record_type')=='clip']
 sample=root/'artifacts/game-character-voices-20261211-sample.zip';pick=[]
 for lang in ['CN','JPN']:
  for name in ['乌娜','光海石榴']:
   found=[r for r in clips if r['language']==lang and f'/角色台词/{name}/' in r['asset_path'] and '/初次见面' in r['asset_path']]
   assert len(found)==1;pick.extend(found)
 with zipfile.ZipFile(sample,'w',zipfile.ZIP_DEFLATED,compresslevel=5) as z:
  for r in pick:z.write(out/r['file'],r['file'])
  z.writestr('README.txt','语音样本：乌娜、光海石榴的中文和日文「初次见面」共4条。WAV，保留源采样率及声道。完整语音见全量音频包。')
 with zipfile.ZipFile(sample) as z:assert z.testzip() is None
 print(json.dumps({'sample':str(sample),'clips':len(pick),'bytes':sample.stat().st_size},ensure_ascii=True));sys.exit(0)
s=json.loads((out/'summary.json').read_text(encoding='utf-8'));assert s['audio_files']==s['validation_passed']==8381 and not s['missing_assets']
class Check(HTMLParser):
 def handle_starttag(self,tag,attrs):
  for k,v in attrs:
   if k in ['href','src'] and not v.startswith(('http','#')):assert (out/v).resolve().is_file(),v
Check().feed((out/'index.html').read_text(encoding='utf-8'))
rows=json.loads((out/'results.json').read_text(encoding='utf-8-sig'));clips=[r for r in rows if r.get('record_type')=='clip']
# A self-contained player can be unpacked next to any selection of the audio packages.
player=root/'artifacts/game-character-voices-20261211-player.zip'
page=(out/'index.html').read_text(encoding='utf-8');start=page.index('<h2>下载完整音频</h2>');end=page.index('<p><a href="voice-list.csv">',start)
page=page[:start]+'<p>本页用于已解压的语音文件。请把需要的中文或日文音频包解压到此页所在目录；未下载的文件无法播放。</p>'+page[end:]
with zipfile.ZipFile(player,'w',zipfile.ZIP_DEFLATED,compresslevel=5) as z:
 z.writestr('index.html',page)
 for fn in ['README.txt','voice-list.csv','character-map.csv','character-map.json','source-asset-map.csv','coverage.json','validation.json','SHA256SUMS.txt']:z.write(out/fn,fn)
with zipfile.ZipFile(player) as z:assert z.testzip() is None
sample=root/'artifacts/game-character-voices-20261211-sample.zip'
pick=[]
for lang in ['CN','JPN']:
 for name in ['乌娜','光海石榴']:
  matched=[r for r in clips if r['language']==lang and f'/角色台词/{name}/' in r['asset_path'] and '/初次见面' in r['asset_path']]
  assert len(matched)==1,(lang,name,len(matched));pick.extend(matched)
with zipfile.ZipFile(sample,'w',zipfile.ZIP_DEFLATED,compresslevel=5) as z:
 for r in pick:z.write(out/r['file'],r['file'])
 z.writestr('README.txt','语音样本：乌娜、光海石榴的中文和日文「初次见面」共4条。WAV，保留源采样率及声道。完整语音见全量音频包。')
with zipfile.ZipFile(sample) as z:assert z.testzip() is None
cn=[p for p in s['archives'] if p['language']=='CN'];jp=[p for p in s['archives'] if p['language']=='JPN']
text=f'''# 全部本地角色语音导出\n\n已导出8381条WAV，CN中文4469条、JPN日文3912条，总时长约16小时51分48秒。全部8381个官方Voice音频资产和220个bundle均覆盖，0失败、0缺失、0全静音。\n\n[搜索试听与下载全部分包](index.html) · [语音清单](voice-list.csv) · [角色映射](character-map.csv)\n\n全量分包：中文{len(cn)}包、日文{len(jp)}包，合计{s['zip_bytes']/1024**3:.2f} GiB；每包独立，可按需下载。每条音频为16-bit PCM，保留源44.1kHz/48kHz与单/双声道，没有额外重采样。\n\n角色台词4566条、37个具名角色，CN33/JPN34；另有剧情、教程、道具、采集等3815条，一并导出。配置ID为补充参考，名称与源路径以当前官方manifest为准。\n\n[离线试听页面包](../{player.name}) 解压到音频包同一目录即可搜索试听；无需解压全部语言。 [四条双语样本包](../{sample.name}) 可先试播。\n\n## 独立音频包\n\n'''
for p in s['archives']:text+=f'- [{p["language"]}：{p["file"]}](../{p["file"]}) — {p["clips"]}条，{p["bytes"]/1024**2:.1f} MiB\n'
text+='\n完整验证记录：[validation.json](validation.json)，压缩包SHA256：[SHA256SUMS.txt](SHA256SUMS.txt)。所有ZIP均通过完整CRC检查。全部指本地官方清单2026-11-25-19-54-41的Voice目录音频，不能保证覆盖其他版本或未下发内容。\n'
(out/'交付说明.md').write_text(text,encoding='utf-8')
(out/'delivery-validation.json').write_text(json.dumps({'html_links':'pass','audio_assets':8381,'zip_crc':'all_pass','player':str(player),'sample':str(sample),'archive_count':len(s['archives']),'zip_bytes':s['zip_bytes']},ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps({'archive_count':len(s['archives']),'cn_parts':len(cn),'jpn_parts':len(jp),'zip_bytes':s['zip_bytes'],'player_bytes':player.stat().st_size,'sample_bytes':sample.stat().st_size},ensure_ascii=True))
