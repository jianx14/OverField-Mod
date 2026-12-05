"""Independent ZIP integrity, YooAsset bundle-record and UnityFS reconstruction checks."""
import argparse, hashlib, json, pathlib, re, struct, zipfile, zlib

def main():
    ap=argparse.ArgumentParser(__doc__)
    ap.add_argument('archive',type=pathlib.Path,nargs='?',default=pathlib.Path(__file__).with_name('overlay.zip'))
    a=ap.parse_args()
    with zipfile.ZipFile(a.archive) as z:
        assert z.testzip() is None
        meta=json.loads(z.read('metadata.json'))
        assert len(z.namelist())==16 and len(set(z.namelist()))==16
        assert set(z.namelist())=={'metadata.json'}|{r['name'] for r in meta['files']}
        for item in meta['files']:
            data=z.read(item['name'])
            assert len(data)==item['size'] and hashlib.sha256(data).hexdigest()==item['sha256']
        public={n.removeprefix('public/'):z.read(n) for n in z.namelist() if n.startswith('public/')}
        prefix='PackageManifest_DefaultPackage'
        manifest=public[f'{prefix}_{meta["version"]}.bytes']
        assert public[f'{prefix}_{meta["version"]}.hash']==hashlib.md5(manifest).hexdigest().encode()
        assert public[prefix+'.version']==meta['version'].encode()
        assert hashlib.sha256(manifest).hexdigest()==meta['manifestSha256']
        pattern=re.compile(rb'\.bundle.{4}\x20\x00([a-f0-9]{32})\x08\x00([a-f0-9]{8})(.{8})',re.S)
        matches=list(pattern.finditer(manifest))
        assert len(matches)==meta['bundleCount']==8944
        # Every new binary resource has a matching exact MD5/CRC/size manifest record.
        new_records={}
        for name,data in public.items():
            if not name.endswith('.bundle'):continue
            digest=hashlib.md5(data).hexdigest()
            assert name==digest+'.bundle'
            records=[m for m in matches if m[1].decode()==digest]
            assert len(records)==1
            record=records[0]
            assert record[2]==struct.pack('<I',zlib.crc32(data)).hex().encode()
            assert struct.unpack('<Q',record[3])[0]==len(data)
            new_records[name]=record
        assert len(new_records)==9
        # Decode the generated UnityFS without the generator's upstream codecs.
        data=public[meta['configMd5']+'.bundle']
        h=data.index(b'\0',data.index(b'\0',12)+1)+1
        total,packed,unpacked,flags=struct.unpack_from('>QIII',data,h)
        assert total==len(data) and flags&63==0 and packed==unpacked
        start=(h+20+15)&~15; info=data[start:start+packed]
        count,=struct.unpack_from('>I',info,16)
        pos=(start+packed+15)&~15; node=bytearray()
        def lz4(raw,expected):
            out=bytearray(); p=0
            while p<len(raw):
                token=raw[p];p+=1; literal=token>>4
                if literal==15:
                    while True:
                        q=raw[p];p+=1;literal+=q
                        if q!=255:break
                out+=raw[p:p+literal];p+=literal
                if p==len(raw):break
                distance=raw[p]|raw[p+1]<<8;p+=2; length=(token&15)+4
                if token&15==15:
                    while True:
                        q=raw[p];p+=1;length+=q
                        if q!=255:break
                assert 0<distance<=len(out)
                for _ in range(length):out.append(out[-distance])
            assert len(out)==expected
            return out
        for i in range(count):
            rawsize,size,mode=struct.unpack_from('>IIH',info,20+10*i)
            raw=data[pos:pos+size];pos+=size
            assert mode in (0,2,3)
            node.extend(raw if mode==0 else lz4(raw,rawsize))
            assert mode!=0 or size==rawsize
        assert pos==len(data)
        assert struct.unpack_from('>Q',node,24)[0]==len(node)
        record=new_records[meta['configMd5']+'.bundle']
        assert struct.unpack_from('<I',manifest,record.start(1)-6)[0]==zlib.crc32(node)
        directory=20+10*count
        assert struct.unpack_from('>IQQ',info,directory)==(1,0,len(node))
        base=z.read(f'baseline/{prefix}_{meta["baseVersion"]}.bytes')
        assert hashlib.sha256(base).hexdigest()==meta['baseManifestSha256']
        assert z.read(f'baseline/{prefix}_{meta["baseVersion"]}.hash')==hashlib.md5(base).hexdigest().encode()
        assert hashlib.md5(z.read('baseline/'+meta['baseConfigMd5']+'.bundle')).hexdigest()==meta['baseConfigMd5']
        result={'passed':True,'zipEntries':16,'manifestBundles':len(matches),'verifiedNewBundles':9,'portraitBundles':len(meta['portraits']),'version':meta['version'],'configSerializedBytes':len(node),'zipSha256':hashlib.sha256(a.archive.read_bytes()).hexdigest()}
        a.archive.with_name('verification.json').write_text(json.dumps(result,indent=2)+'\n','utf-8')
        print(json.dumps(result,indent=2))
if __name__=='__main__':main()
