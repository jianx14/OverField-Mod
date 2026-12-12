"""Offline read-only coverage audit. No extraction, live API, or game writes.
Run from workspace: python tools/VoiceCatalogReview/review_catalog.py
"""
import sys,json,csv,collections,hashlib,re,importlib.util
from pathlib import Path
sys.dont_write_bytecode=True
ROOT=Path(__file__).resolve().parents[2]
OUT=ROOT/'artifacts/voice-catalog-review-20261211'
MANIFEST=Path('D:/TapTap/PC Games/176228/launcher_Data/yoo/DefaultPackage/ManifestFiles/PackageManifest_DefaultPackage_2026-11-25-19-54-41.bytes')
spec=importlib.util.spec_from_file_location('model_mapper',ROOT/'tools/ModelExport/map_models.py')
mod=importlib.util.module_from_spec(spec);spec.loader.exec_module(mod)
m=mod.parse_manifest(MANIFEST)
OUT.mkdir(parents=True,exist_ok=True)
def dump(name,obj):
    (OUT/name).write_text(json.dumps(obj,ensure_ascii=False,indent=2),encoding='utf-8')
def csvdump(name,rows,fields):
    with (OUT/name).open('w',encoding='utf-8-sig',newline='') as f:
        w=csv.DictWriter(f,fieldnames=fields);w.writeheader()
        for row in rows:
            w.writerow({k:json.dumps(row.get(k),ensure_ascii=False) if isinstance(row.get(k),(dict,list)) else row.get(k,'') for k in fields})
PREFIX='Assets/ResBundle/Voice/'
EXTS={'.mp3','.wav','.ogg','.aif','.aiff','.flac','.m4a','.aac','.wem','.bank'}
voice=[a for a in m['assets'] if a['asset_path'].lower().startswith(PREFIX.lower())]
voice_audio=[a for a in voice if Path(a['asset_path']).suffix.lower() in EXTS]
voice_non_audio=[a for a in voice if a not in voice_audio]
configpath=ROOT/'private-server/Lolo/Resource/Excel/Voice.json'
charpath=ROOT/'private-server/Lolo/Resource/Excel/Character.json'
vc=json.loads(configpath.read_text(encoding='utf-8-sig'))
cc=json.loads(charpath.read_text(encoding='utf-8-sig'))
# Only explicit Character.VoiceID -> VoiceCharacter.ID -> SoundPath links.
character_links=collections.defaultdict(list)
for row in vc.get('VoiceCharacter',{}).get('Datas',[]):
    names=sorted({i['SoundPath'].split('/')[1] for i in row.get('VoiceCharacterItem',[]) if i.get('SoundPath','').startswith('角色台词/')})
    matches=[r for r in cc.get('Character',{}).get('Datas',[]) if r.get('VoiceID')==row.get('ID')]
    for name in names:
        character_links[name].append({'voice_config_id':row['ID'],'character_ids':[r['ID'] for r in matches], 'model_paths':[r.get('AssetFullName','') for r in matches], 'source':'Character.Character.Datas[].VoiceID = Voice.VoiceCharacter.Datas[].ID; name from VoiceCharacterItem.SoundPath', 'example_sound_path':next(i['SoundPath'] for i in row['VoiceCharacterItem'] if i.get('SoundPath','').startswith('角色台词/'+name+'/'))})
# Exact SoundPath matches only; preserve literal TextSpeaker, never infer IDs from it.
config_index=collections.defaultdict(list)
def walk(node,trace):
    if isinstance(node,dict):
        if isinstance(node.get('SoundPath'),str):
            config_index[node['SoundPath']].append({'table_pointer':trace,'config_row_id':node.get('ID'),'text_speakers':sorted(set(s for s in node.get('TextSpeaker',[]) if s))})
        for k,v in node.items():walk(v,trace+'/'+k)
    elif isinstance(node,list):
        for i,v in enumerate(node):walk(v,trace+'/'+str(i))
walk(vc,'')
assets=[]; groups=collections.defaultdict(list); roles=collections.defaultdict(lambda:collections.defaultdict(list))
for a in voice_audio:
    parts=a['asset_path'][len(PREFIX):].split('/');lang,section=parts[:2]
    name=parts[2] if section=='角色台词' else ''
    rel='/'.join(parts[1:]);stem=str(Path(rel).with_suffix('')).replace('\\','/')
    evidence=config_index.get(stem,[])
    row=dict(a,language=lang,section=section,character_name=name,relative_path=rel,bundle_name=m['bundles'][a['bundle_id']]['name'],config_exact_matches=evidence)
    assets.append(row);groups[(lang,section)].append(row)
    if name:roles[name][lang].append(row)
mapping=[]
for name,langs in sorted(roles.items()):
    row={'character_name':name,'name_source':'manifest path /Voice/{language}/角色台词/{name}/','character_links':character_links.get(name,[])}
    for lang in ['CN','JPN']:
        aa=langs.get(lang,[])
        row[lang+'_asset_count']=len(aa);row[lang+'_bundle_ids']=sorted({a['bundle_id'] for a in aa});row[lang+'_example_path']=aa[0]['asset_path'] if aa else ''
    row['character_ids']=sorted({i for link in row['character_links'] for i in link['character_ids']})
    mapping.append(row)
dump('character-map.json',mapping)
csvdump('character-map.csv',mapping,['character_name','character_ids','CN_asset_count','JPN_asset_count','CN_bundle_ids','JPN_bundle_ids','CN_example_path','JPN_example_path','character_links','name_source'])
dump('voice-assets.json',assets)
csvdump('voice-assets.csv',assets,['id','asset_path','language','section','character_name','bundle_id','bundle_name','config_exact_matches'])
group_rows=[{'language':lang,'section':sec,'asset_count':len(aa),'primary_bundle_count':len({a['bundle_id'] for a in aa}),'example_path':aa[0]['asset_path']} for (lang,sec),aa in sorted(groups.items())]
dump('groups.json',group_rows)
primary=sorted({a['bundle_id'] for a in voice_audio})
def closure(ids):
    seen=set(ids);pending=list(ids)
    while pending:
        for i in m['bundles'][pending.pop()]['dependency_ids']:
            if i not in seen:seen.add(i);pending.append(i)
    return sorted(seen)
def bundle_record(i):
    b=dict(m['bundles'][i]);h=b['hash'];base=MANIFEST.parents[3]
    candidates=[base/'StreamingAssets/yoo/DefaultPackage'/(h+'.bundle'),base/'yoo/DefaultPackage/CacheFiles'/h[:2]/h/'__data']
    b['local_size_matches']=[str(p) for p in candidates if p.is_file() and p.stat().st_size==b['size']]
    return b
bundles=[bundle_record(i) for i in closure(primary)]
dump('primary-and-dependency-bundles.json',bundles)
discovery=json.loads((ROOT/'artifacts/voice-export-20261211/discovery.json').read_text(encoding='utf-8-sig'))
dpaths={a['asset_path'] for a in discovery['assets']};vpaths={a['asset_path'] for a in voice_audio}
nonvoice_audio=[a for a in m['assets'] if Path(a['asset_path']).suffix.lower() in EXTS and a['asset_path'] not in vpaths]
# Scan all paths, addresses, and bundle names independently of discovery's keyword filter.
keyword=re.compile(r'voice|vocal|dialog|speech|spoken|narrat|台词|语音|对白|配音',re.I)
other_named=[a for a in m['assets'] if a['asset_path'] not in vpaths and keyword.search(a['asset_path']+' '+a['address'])]
voice_named_bundles=[b for b in m['bundles'] if 'voice' in b['name'].lower()]
nonprimary_voice_bundles=[b for b in voice_named_bundles if b['id'] not in primary]
dump('outside-voice-audio.json',nonvoice_audio)
dump('other-named-candidates.json',other_named)
langs=collections.Counter(a['language'] for a in assets)
char_langs={l:sum(bool(r[l+'_asset_count']) for r in mapping) for l in ['CN','JPN']}
relative={l:{a['relative_path'] for a in assets if a['language']==l} for l in langs}
coverage={'manifest':{'path':str(MANIFEST),'version':m['version'],'sha256':hashlib.sha256(MANIFEST.read_bytes()).hexdigest(),'total_assets':len(m['assets']),'total_bundles':len(m['bundles']),'excluded_special_manifest':'5018 is a special modified manifest; not used'},'selection':{'prefix':PREFIX,'audio_extensions':sorted(EXTS),'voice_path_assets':len(voice),'voice_audio_assets':len(assets),'voice_path_non_audio':voice_non_audio,'primary_bundle_count':len(primary),'primary_bundle_ids':primary,'primary_plus_dependency_count':len(bundles),'all_primaries_local_size_match':all(b['local_size_matches'] for b in bundles if b['id'] in primary),'missing_local_bundle_ids':[b['id'] for b in bundles if not b['local_size_matches']],'local_verification':'existence + exact manifest size only; no payload decoding, MD5 or CRC verification'},'languages':dict(langs),'language_folder_notes':'Japanese is JPN; no JP/EN/KR etc under Voice in this official manifest. Counts describe catalog presence, not equivalent content.','character_group_count':len(mapping),'characters_per_language':char_langs,'character_line_assets_per_language':{l:sum(r[l+'_asset_count'] for r in mapping) for l in char_langs},'characters_only_CN':[r['character_name'] for r in mapping if r['CN_asset_count'] and not r['JPN_asset_count']],'characters_only_JPN':[r['character_name'] for r in mapping if r['JPN_asset_count'] and not r['CN_asset_count']],'groups':group_rows,'language_relative_path_differences':{'only_CN_count':len(relative['CN']-relative['JPN']),'only_JPN_count':len(relative['JPN']-relative['CN']),'only_CN':sorted(relative['CN']-relative['JPN']),'only_JPN':sorted(relative['JPN']-relative['CN'])},'discovery_comparison':{'discovery_assets':len(discovery['assets']),'missing_voice_audio_paths':sorted(vpaths-dpaths),'extra_discovery_asset_count':len(dpaths-vpaths),'extra_discovery_paths':sorted(dpaths-vpaths),'discovery_bundle_count':len(discovery.get('bundles',[]))},'outside_voice_audio':{'count':len(nonvoice_audio),'prefixes':dict(collections.Counter('/'.join(a['asset_path'].split('/')[:4]) for a in nonvoice_audio)),'inventory':'outside-voice-audio.json'},'other_named_candidate_count':len(other_named),'other_named_candidates_inventory':'other-named-candidates.json','voice_named_bundle_count':len(voice_named_bundles),'voice_named_bundles_not_audio_primaries':nonprimary_voice_bundles,'mapping_evidence':{'config_sources':[str(configpath.relative_to(ROOT)),str(charpath.relative_to(ROOT))],'config_sources_status':'Existing local server JSON; version may differ from official current manifest. Used only explicit joins, never to exclude manifest assets.','roles_with_explicit_character_id':sum(bool(r['character_ids']) for r in mapping),'roles_without_explicit_character_id':[r['character_name'] for r in mapping if not r['character_ids']],'voice_assets_with_exact_config_soundpath':sum(bool(a['config_exact_matches']) for a in assets),'speaker_label_note':'TextSpeaker retained verbatim per exact SoundPath. A multi-speaker recording is not assigned a single inferred character ID.'}}
coverage['selection']['voice_audio_extension_counts']=dict(collections.Counter(Path(a['asset_path']).suffix.lower() for a in assets))
coverage['other_named_candidate_extensions']=dict(collections.Counter(Path(a['asset_path']).suffix.lower() for a in other_named))
coverage['other_named_candidates_missing_from_discovery']=[a['asset_path'] for a in other_named if a['asset_path'] not in dpaths]
coverage['voice_named_nonprimary_bundle_references']=[{'bundle_id':b['id'],'direct_asset_paths':[a['asset_path'] for a in m['assets'] if a['bundle_id']==b['id']], 'dependent_bundles':[{'id':x['id'],'name':x['name']} for x in m['bundles'] if b['id'] in x['dependency_ids']]} for b in nonprimary_voice_bundles]
coverage['limitations']=['Catalog-level audit only; no bundle extraction or decoding. Audio hidden inside serialized .asset/.prefab/shared bundles cannot be conclusively excluded by path alone.', 'CN/JPN path symmetry is not proof of the same recording or speaker. Other locales absent only in the selected official manifest.', 'Existing server config JSON version is not certified against this manifest. Explicit joins are supplemental evidence only.']
assert len(assets)==sum(langs.values())==sum(x['asset_count'] for x in group_rows)
assert len(assets)==len({a['id'] for a in assets})==len(vpaths)
assert len(mapping)==len(set(roles))
assert not (vpaths-dpaths), 'Discovery misses voice audio assets'
dump('coverage.json',coverage)
print(json.dumps({k:coverage[k] for k in ['selection','languages','character_group_count','characters_per_language','character_line_assets_per_language','characters_only_CN','characters_only_JPN','outside_voice_audio','other_named_candidate_count','voice_named_bundle_count','mapping_evidence']},ensure_ascii=True,indent=2))
