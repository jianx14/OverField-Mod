"""Independently validate decoded WAV output, package and build an offline searchable player."""
from pathlib import Path
import json,csv,io,wave,hashlib,zipfile,collections,html,struct,time
root=Path(__file__).resolve().parents[2];out=root/'artifacts/voice-export-20261211'
rows=json.loads((out/'results.json').read_text(encoding='utf-8-sig'))
clips=[r for r in rows if r.get('record_type')=='clip']
assets=json.loads((out/'voice-assets.json').read_text(encoding='utf-8'))
expected={a['asset_path'] for a in assets}
assert len(clips)==len(expected)==8381
assert {r['asset_path'] for r in clips}==expected
assert len({r['file'] for r in clips})==len(clips)
assert all(r['status']=='ok' for r in clips),collections.Counter(r['status'] for r in clips)
checks=[]
for r in clips:
 p=out/r['file'];assert p.resolve().is_relative_to((out/'audio').resolve())
 with wave.open(str(p),'rb') as w:
  rate,channels,bits,n=w.getframerate(),w.getnchannels(),w.getsampwidth()*8,w.getnframes()
  data=w.readframes(n);assert len(data)==n*channels*bits//8
  assert w.readframes(1)==b''
 assert (rate,channels,bits)==(r['rate'],r['channels'],r['bits'])
 assert n>0 and abs(n/rate-r['seconds'])<1/rate
 assert bits==16
 samples=__import__('numpy').frombuffer(data,dtype='<i2')
 peak=int(__import__('numpy').abs(samples.astype('int32')).max());nonzero=int(__import__('numpy').count_nonzero(samples))
 assert (peak,nonzero)==(r['peak'],r['nonzero'])
 r['sha256']=hashlib.sha256(p.read_bytes()).hexdigest()
 checks.append(dict(file=r['file'],frames=n,rate=rate,channels=channels,bits=bits,seconds=n/rate,nonzero=nonzero,peak=peak,sha256=r['sha256'],status='pass'))
(out/'validation.json').write_text(json.dumps(checks,ensure_ascii=False,indent=2),encoding='utf-8')
fields=['language','asset_path','name','file','seconds','rate','channels','bits','bytes','peak','nonzero','silent','sourceCompression','sha256','bundle','pathID']
s=io.StringIO(newline='');cw=csv.DictWriter(s,fieldnames=fields,extrasaction='ignore');cw.writeheader();cw.writerows(sorted(clips,key=lambda r:r['file']));(out/'voice-list.csv').write_bytes(s.getvalue().encode('utf-8-sig'))
review=root/'artifacts/voice-catalog-review-20261211'
for fn in ['character-map.json','character-map.csv','coverage.json']:(out/fn).write_bytes((review/fn).read_bytes())
(out/'source-asset-map.csv').write_bytes((review/'voice-assets.csv').read_bytes())
langs=collections.Counter(r['language'] for r in clips)
readme=f'''角色语音导出 2026-12-11\n\n共{len(clips)}条WAV：中文CN {langs['CN']}、日文JPN {langs['JPN']}。官方清单2026-11-25-19-54-41中Assets/ResBundle/Voice/的全部8381个音频资产均已覆盖，220个bundle核验大小/MD5/CRC通过，无本地缺包。\n\n使用AssetStudio/FMOD离线解码为PCM WAV；保留原始采样率和声道。WAV无损保留本次解码采样，游戏源音频可能采用有损编码。全部音频逐个验证WAV帧数、采样率、时长和采样峰值；静音资源不擅自丢弃。\n\n目录audio/CN和audio/JPN按原资产路径分类。角色台词分37个具名角色：CN33、JPN34；语言不对称按源保留。剧情/教程/采集/道具等也全部导出，F07等原始编号不臆测角色名称。character-map.csv为角色配置映射；中文名来自当前官方资源路径，35个角色ID使用本地现成配置明确连接，配置版本未认证为当前官方版本，仅作补充参考。\n\n所有ZIP都是独立压缩包，可以按需解压；全部解压至同一目录后使用playlist.m3u8播放，voice-list.csv搜索原始资源路径。浏览器试听页index.html依赖相同目录下audio及ZIP，不要单独移动页面。\n\n本次全部指当前本地官方资源清单中的语音，不保证其他版本、服务器尚未下发的资源也在此范围内。未修改游戏文件。\n'''
(out/'README.txt').write_text(readme,encoding='utf-8-sig')
(out/'playlist.m3u8').write_text('#EXTM3U\n'+''.join(f"#EXTINF:{r['seconds']:.3f},{r['language']} / {r['name']}\n{r['file']}\n" for r in sorted(clips,key=lambda r:r['file'])),encoding='utf-8')
# Keep each original character/category directory together where possible.
groups=collections.defaultdict(list)
for r in sorted(clips,key=lambda r:r['file']):
 rel=Path(r['file']);groups['/'.join(rel.parts[:4])].append(r)
parts=[];part=[];size=0;language=None
for _,group in sorted(groups.items()):
 for r in group:
  n=(out/r['file']).stat().st_size
  if part and (size+n>850*1024**2 or language!=r['language']):parts.append(part);part=[];size=0
  part.append(r);size+=n;language=r['language']
if part:parts.append(part)
packages=[];union=set()
for i,part in enumerate(parts,1):
 lang=part[0]['language'];path=root/f'artifacts/game-character-voices-20261211-{lang}-part{i:02}.zip'
 with zipfile.ZipFile(path,'w',zipfile.ZIP_DEFLATED,compresslevel=5) as z:
  for r in part:z.write(out/r['file'],r['file']);union.add(r['file'])
  for fn in ['README.txt','voice-list.csv','character-map.csv','character-map.json','coverage.json','validation.json','bundle-verification.json','playlist.m3u8','source-asset-map.csv','results-shared-audit.json']:z.write(out/fn,fn)
 with zipfile.ZipFile(path) as z:assert z.testzip() is None
 packages.append(dict(file=path.name,language=lang,clips=len(part),bytes=path.stat().st_size,sha256=hashlib.sha256(path.read_bytes()).hexdigest(),zip_crc='pass'))
 assert path.stat().st_size<1024**3
 print(json.dumps(packages[-1],ensure_ascii=True),flush=True)
assert union=={r['file'] for r in clips}
(out/'archives.json').write_text(json.dumps(packages,ensure_ascii=False,indent=2),encoding='utf-8')
(out/'SHA256SUMS.txt').write_text(''.join(p['sha256']+'  '+p['file']+'\n' for p in packages),encoding='utf-8')
summary=dict(audio_files=len(clips),language_counts=langs,total_seconds=sum(r['seconds'] for r in clips),wav_bytes=sum((out/r['file']).stat().st_size for r in clips),zip_bytes=sum(p['bytes'] for p in packages),silent_files=[r['file'] for r in clips if r['nonzero']==0],validation_passed=len(checks),missing_assets=[],archives=packages)
(out/'summary.json').write_text(json.dumps(summary,ensure_ascii=False,indent=2),encoding='utf-8')
# Encode strings as JSON and write only textContent, avoiding source names as HTML.
webrows=[dict(language=r['language'],name=r['name'],path=r['asset_path'],file=r['file'],seconds=round(r['seconds'],3)) for r in sorted(clips,key=lambda r:r['file'])]
links=''.join(f'<li><a href="../{p["file"]}">{p["language"]} 包{i}：{p["clips"]}条 / {p["bytes"]/1024**2:.1f} MiB</a></li>' for i,p in enumerate(packages,1))
page='''<!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>角色语音导出与试听</title><style>body{max-width:1100px;margin:32px auto;padding:0 20px;font:16px/1.6 system-ui;color:#253046}input{padding:10px;width:65%}select{padding:10px}table{width:100%;border-collapse:collapse}td,th{text-align:left;border-bottom:1px solid #dde;padding:8px}audio{width:100%;position:sticky;top:0;background:white}small{color:#678}a{color:#2463bb}</style><h1>角色语音导出与试听</h1><p>共8381条：CN中文4469条，JPN日文3912条。包括37个具名角色的台词，以及剧情、教程、道具与采集等语音。WAV保留解码后的原始采样率与声道。</p><h2>下载完整音频</h2><ul>'''+links+'''</ul><p>各包独立，按需下载；全部解压到同一目录可播放完整播放列表。</p><p><a href="voice-list.csv">语音清单CSV</a> · <a href="character-map.csv">角色映射CSV</a> · <a href="README.txt">说明</a> · <a href="SHA256SUMS.txt">SHA256</a></p><h2>搜索与试听</h2><audio id="player" controls preload="none"></audio><p id="playing">选择一条语音试听。原始分类编号按源保留。</p><p><input id="q" placeholder="搜索角色、台词或原始资源路径"><select id="lang"><option value="">全部语言</option><option>CN</option><option>JPN</option></select></p><p id="count"></p><table><thead><tr><th>语音</th><th>语言 / 时长</th><th>试听</th></tr></thead><tbody id="rows"></tbody></table><script>const data=__DATA__;const q=document.getElementById('q'),lang=document.getElementById('lang'),tb=document.getElementById('rows');function render(){const term=q.value.toLowerCase(),list=data.filter(r=>(!lang.value||r.language===lang.value)&&r.path.toLowerCase().includes(term));document.getElementById('count').textContent='匹配 '+list.length+' 条，每次显示前200条；缩小搜索范围可定位更多。';tb.replaceChildren();for(const r of list.slice(0,200)){const tr=document.createElement('tr'),td=document.createElement('td'),meta=document.createElement('td'),act=document.createElement('td'),b=document.createElement('button'),a=document.createElement('a');td.textContent=r.path.replace('Assets/ResBundle/Voice/','');meta.textContent=r.language+' / '+r.seconds+'s';b.textContent='播放';b.onclick=()=>{const player=document.getElementById('player');player.src=r.file.split('/').map(encodeURIComponent).join('/');player.play();document.getElementById('playing').textContent=td.textContent};a.href=r.file.split('/').map(encodeURIComponent).join('/');a.textContent=' 打开WAV';act.append(b,a);tr.append(td,meta,act);tb.append(tr)}}q.oninput=render;lang.onchange=render;render();</script></html>'''
(out/'index.html').write_text(page.replace('__DATA__',json.dumps(webrows,ensure_ascii=False).replace('<','\\u003c')),encoding='utf-8')
print(json.dumps(summary,ensure_ascii=True),flush=True)
