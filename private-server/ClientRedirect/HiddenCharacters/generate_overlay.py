"""Offline hidden-character-only overlay for the pinned TapTap evening release.
Never writes to gameRoot. Requires Python 3.10+, standard library only.
Usage: python generate_overlay.py --game-root ... --sources ... --launcher-zip ...
"""
import argparse, ast, hashlib, importlib, json, pathlib, re, struct, sys, types, zipfile, zlib

COMMIT = '3dc48e5997c44bbef63ba3518821185dd3bbca75'
BASE = '2026-11-25-19-54-41'
CONFIG = '63fd83b3b51cecbc1d604f40f76db609'
ARCHIVE_SHA = 'ff3446be82b9cee027460f2f12bb87630de3bc6c49280c0d6db90301dd02e3cb'
SOURCE_SHAS = {
    'hidden_characters.py': 'b4f0234d31258713401cb03b1590f5bad34e0b72fe272416ee1015e3c4072b19',
    'hidden_character_assets.py': '807cf4bde0c891378bb98ec98b226ca60b0d25beffc3890adea670fe37c8f5e2',
    'plaza_assets.py': '599c9b22d92f45382388a84d4231569d572acc961f2e0bab341817e841aa0da1',
    'sprite_manifest.py': '8ffddd5de7fab2d2c0a18cd5239c8c2e71df50fa1c24cd9608e6fe621ce27a50',
    'client_build_catalog.py': 'da735e4572b698c3cb7295efb3b1a0ae083ee59c69d0237f30b0bf9e759d1e59',
}
def sha(b): return hashlib.sha256(b).hexdigest()
def md5(b): return hashlib.md5(b).hexdigest()

def main():
    ap = argparse.ArgumentParser(__doc__)
    ap.add_argument('--game-root', required=True, type=pathlib.Path)
    ap.add_argument('--sources', required=True, type=pathlib.Path)
    ap.add_argument('--launcher-zip', required=True, type=pathlib.Path)
    ap.add_argument('--output', type=pathlib.Path, default=pathlib.Path(__file__).resolve().parent)
    a = ap.parse_args()
    source = a.sources.resolve()
    for name, digest in SOURCE_SHAS.items():
        if sha((source / name).read_bytes()) != digest:
            raise ValueError('Pinned source hash mismatch: ' + name)
    sys.path.insert(0, str(source))
    # Only import the pinned pure data/codec modules, never a server or launcher entrypoint.
    catalog = importlib.import_module('client_build_catalog')
    hc = importlib.import_module('hidden_characters')
    ha = importlib.import_module('hidden_character_assets')
    tree = ast.parse((source / 'plaza_assets.py').read_text('utf-8'))
    funcs = [n for n in tree.body if isinstance(n, ast.FunctionDef) and n.name in ('_lz4','_varint')]
    assert len(funcs) == 2
    plaza = types.ModuleType('plaza_assets')
    exec(compile(ast.Module(body=funcs, type_ignores=[]), 'pinned-plaza-codecs', 'exec'), plaza.__dict__)
    sys.modules['plaza_assets'] = plaza
    game = types.ModuleType('game_dispatch')
    game.HASH = re.compile(rb'\.bundle.{4}\x20\x00([a-f0-9]{32})\x08\x00[a-f0-9]{8}(.{8})', re.S)
    sys.modules['game_dispatch'] = game
    sm = importlib.import_module('sprite_manifest')
    root = a.game_root / 'launcher_Data/yoo/DefaultPackage'
    manifest = (root / f'ManifestFiles/PackageManifest_DefaultPackage_{BASE}.bytes').read_bytes()
    allowed = {catalog.TAPTAP_RESOURCES.patches[BASE].digest, sm.PINNED_MANIFESTS[BASE]}
    assert sha(manifest) in allowed, 'Unsupported original manifest'
    blob = (root / f'CacheFiles/{CONFIG[:2]}/{CONFIG}/__data').read_bytes()
    assert md5(blob) == CONFIG, 'Unsupported original configuration bundle'
    header = blob.index(b'\0', blob.index(b'\0',12)+1)+1
    size, packed, info_size, flags = struct.unpack_from('>QIII',blob,header)
    assert size == len(blob) and flags == 0x243
    start = (header+20+15)&~15
    info = bytearray(plaza._lz4(blob[start:start+packed],info_size))
    count, = struct.unpack_from('>I',info,16)
    pos = (start+packed+15)&~15
    node, chunks = bytearray(), []
    for i in range(count):
        size, length, mode = struct.unpack_from('>IIH',info,20+10*i)
        raw = blob[pos:pos+length]; pos += length
        assert mode in (0,2,3)
        node.extend(plaza._lz4(raw,size) if mode else raw)
        chunks.append((size,raw))
    assert pos == len(blob)
    original = bytes(node)
    def sheets(n):
        result = {}
        for sheet in ('Character','UI'):
            _,_,_,begin,length = ha.text_asset(n,sheet)
            result[sheet] = bytes(n[begin:begin+length])
        return result
    before = sheets(node)
    ha.apply(node)
    after = sheets(node)
    def rows(data):
        return {next(ha._parts(row))[1]: ha._role_values(row) for group, body, _ in ha._parts(data) if group==1 for field,row,_ in ha._parts(body) if field==1}
    oldrows, newrows = rows(before['Character']), rows(after['Character'])
    expected = hc.overrides(oldrows)
    for key, fields in expected.items():
        for field,value in fields.items(): assert newrows[key][field] == value, (key,field)
    assert set(expected) == set(hc.REQUIRES_RESOURCES) and len(expected)==9
    # Untouched Character rows and all unrelated TextAssets remain byte-identical.
    def rawrows(data):
        return {next(ha._parts(row))[1]:row for group, body, _ in ha._parts(data) if group==1 for field,row,_ in ha._parts(body) if field==1}
    for key,value in rawrows(before['Character']).items():
        if key not in expected: assert rawrows(after['Character'])[key] == value
    for group,body,_ in ha._parts(after['UI']):
        if group in (1,2):
            uirows = {next(ha._parts(row))[1]:[value.decode() for field,value,_ in ha._parts(row) if field==2] for field,row,_ in ha._parts(body) if field==1}
            for key in hc.ROLES: assert uirows[key] == list(hc.artwork(key,group))
    # Preserve original compressed blocks except blocks whose serialized bytes changed.
    blocks=[]; offset=0
    for i,(size,raw) in enumerate(chunks):
        if original[offset:offset+size] != node[offset:offset+size]:
            raw=node[offset:offset+size]; struct.pack_into('>IIH',info,20+10*i,size,size,0)
        blocks.append(raw); offset+=size
    if offset<len(node):
        directory=20+10*count
        assert struct.unpack_from('>IQQ',info,directory)==(1,0,offset)
        struct.pack_into('>Q',info,directory+12,len(node))
        extra=node[offset:]
        info[directory:directory]=struct.pack('>IIH',len(extra),len(extra),0)
        struct.pack_into('>I',info,16,count+1); blocks.append(extra)
    data_start=(start+len(info)+15)&~15
    output=bytearray(blob[:start])
    struct.pack_into('>QIII',output,header,data_start+sum(map(len,blocks)),len(info),len(info),flags&~63)
    output.extend(info); output.extend(bytes(data_start-len(output))); output.extend(b''.join(blocks))
    config=bytes(output); config_id=md5(config)
    # The public source tree omits artwork; the release ZIP is separately pinned.
    assert sha(a.launcher_zip.read_bytes()) == ARCHIVE_SHA, 'Launcher archive SHA256 mismatch'
    artwork=[]; portrait_metadata=[]
    with zipfile.ZipFile(a.launcher_zip) as archive:
        for filename,logical,paths in ha.portrait_groups():
            matches=[n for n in archive.namelist() if n.endswith('/resources/operator/'+filename)]
            assert len(matches)==1, ('Missing/ambiguous portrait',filename,matches)
            data=archive.read(matches[0]); crc,digest=ha._PORTRAIT_FILES[filename]
            assert sha(data)==digest, filename
            artwork.append((logical,crc,data,paths))
            portrait_metadata.append({'source':filename,'name':md5(data)+'.bundle','size':len(data),'sha256':digest})
    updated, sprites = sm.add_bundles(manifest,BASE,artwork)
    revision=hashlib.sha256(config); revision.update(updated)
    version=hc.package_version(revision.hexdigest(),BASE)
    assert hc.supports_roster(version) and catalog.source_edition(version)==BASE
    assert updated.count(CONFIG.encode())==1 and updated.count(BASE.encode())==1
    changed=bytearray(updated.replace(BASE.encode(),version.encode()))
    p=changed.index(CONFIG.encode())
    assert changed[p+32:p+34]==b'\x08\0'
    struct.pack_into('<I',changed,p-6,zlib.crc32(node))
    changed[p:p+32]=config_id.encode()
    changed[p+34:p+42]=struct.pack('<I',zlib.crc32(config)).hex().encode()
    struct.pack_into('<Q',changed,p+42,len(config))
    newmanifest=bytes(changed)
    assert CONFIG.encode() not in newmanifest and newmanifest.count(config_id.encode())==1
    # Validate 8 bundle records and all 42 image addresses are linked into the manifest.
    for logical,crc,data,paths in artwork:
        assert newmanifest.count(md5(data).encode())==1
        for path in paths: assert newmanifest.count(sm.ART_ROOT+path+b'.png')==1
    prefix='PackageManifest_DefaultPackage'
    files={f'public/{prefix}_{version}.bytes':newmanifest,
           f'public/{prefix}_{version}.hash':md5(newmanifest).encode(),
           f'public/{prefix}.version':version.encode(),
           f'public/{config_id}.bundle':config,
           f'baseline/{prefix}_{BASE}.bytes':manifest,
           f'baseline/{prefix}_{BASE}.hash':md5(manifest).encode(),
           f'baseline/{CONFIG}.bundle':blob}
    files.update({'public/'+name:data for name,data in sprites.items()})
    metadata={'schema':1,'upstreamCommit':COMMIT,'build':catalog.BUILD,'baseVersion':BASE,'version':version,
              'baseManifestSha256':sha(manifest),'baseConfigMd5':CONFIG,'configMd5':config_id,
              'manifestSha256':sha(newmanifest),'characters':sorted(expected),'portraits':portrait_metadata,
              'baseBundleCount':8936,'bundleCount':8944,'portraitAssetCount':sum(len(x[3]) for x in artwork),
              'sourceFiles':[{'name':name,'sha256':sha((source/name).read_bytes())} for name in ('hidden_characters.py','hidden_character_assets.py','plaza_assets.py','sprite_manifest.py','client_build_catalog.py')],
              'files':[{'name':name,'sha256':sha(data),'size':len(data)} for name,data in sorted(files.items())],
              'verification':{'characterRows':9,'uiRowsPerGroup':7,'portraitBundles':8,'unrelatedCharacterRowsUnchanged':True,'onlyCharacterAndUIApplied':True}}
    a.output.mkdir(parents=True,exist_ok=True)
    meta=json.dumps(metadata,ensure_ascii=False,indent=2).encode('utf-8')
    with zipfile.ZipFile(a.output/'overlay.zip','w',zipfile.ZIP_DEFLATED,compresslevel=9) as archive:
        for name,data in sorted({**files,'metadata.json':meta}.items()):
            zi=zipfile.ZipInfo(name,(2026,12,5,0,0,0)); zi.compress_type=zipfile.ZIP_DEFLATED
            archive.writestr(zi,data,compress_type=zipfile.ZIP_DEFLATED,compresslevel=9)
    (a.output/'metadata.json').write_bytes(meta)
    print(json.dumps({'version':version,'zipSize':(a.output/'overlay.zip').stat().st_size,'zipSha256':sha((a.output/'overlay.zip').read_bytes()),'portraitBytes':sum(p['size'] for p in portrait_metadata),'configBytes':len(config),'baselineConfigBytes':len(blob)},indent=2))

if __name__=='__main__': main()
