"""Scan all reachable Git objects locally. Findings contain locations only."""
import collections, gzip, json, pathlib, re, subprocess, sys

def git(*args):
    return subprocess.check_output(['git', *args])

patterns={
    'private-key':r'-----BEGIN (?:OPENSSH |RSA |EC |DSA |ENCRYPTED )?PRIVATE KEY-----',
    'token':r'\b(?:gh[pousr]_[\w]{30,}|github_pat_[\w]{35,}|AKIA[A-Z0-9]{16}|sk-[A-Za-z0-9_-]{30,}|xox[baprs]-[\w-]{18,}|AIza[\w-]{35})',
    'credential':r"""(?i)(?:password|passwd|api[_-]?key|secret|access[_-]?token)\s*[:=]\s*["'][^"'\r\n]{8,}|https?://[^\s/:]+:[^\s@/]+@""",
    'vin':r'(?<![A-Z0-9])(?=[A-HJ-NPR-Z0-9]{0,16}[A-Z])[A-HJ-NPR-Z0-9]{13}\d{4}(?![A-Z0-9])',
    'imei':r'(?<![\w.])\d{15}(?![\w.])',
    'email':r'[\w.+-]+@[\w.-]+\.[A-Za-z]{2,}',
    'phone':r'(?<!\w)(?:\+7|8)[ ()-]*9(?:[ ()-]*\d){9}(?!\d)|\+86[ -]*1(?:[ -]*\d){10}',
    'mac':r'(?i)\b[0-9a-f]{2}(?:[:-][0-9a-f]{2}){5}\b',
    'position':r'(?i)(?:\b(?:lat|latitude|lng|lon|longitude)\s*[:=]\s*[-+]?\d+\.\d+|[-+]?\d{1,2}\.\d{5,},\s*[-+]?\d{1,3}\.\d{5,})',
    'serial':r"""(?i)\b(?:serial(?:number)?|ssid|bssid)\s*[:=]\s*["']?[\w.-]{6,}""",
}
checks={k:re.compile(v) for k,v in patterns.items()}
reviewed=json.loads(pathlib.Path(__file__).with_name('history-reviewed.json').read_text())
hits=[]
stats=collections.Counter()
def scan(text,oid,path):
    for kind,rx in checks.items():
        for m in rx.finditer(text):
            value=m.group()
            category=reviewed.get(oid[:12],'review')
            if kind=='email' and value=='GetFileAttributesW@kernel32.dll':category='inno-api-declaration'
            elif kind=='email' and path in ('commit','tag') and value.endswith('@akgai.local'):category='local-git-identity'
            elif kind=='vin' and value.startswith('XXX'):category='fictional-vin'
            hits.append(dict(object=oid[:12],path=path,line=text.count('\n',0,m.start())+1,kind=kind,category=category))

objects=git('rev-list','--objects','--all').decode().splitlines()
proc=subprocess.Popen(['git','cat-file','--batch'],stdin=subprocess.PIPE,stdout=subprocess.PIPE)
for row in objects:
    oid,_,path=row.partition(' ')
    proc.stdin.write((oid+'\n').encode())
    proc.stdin.flush()
    _,kind,size=proc.stdout.readline().decode().split()
    data=proc.stdout.read(int(size))
    assert proc.stdout.read(1)==b'\n'
    stats[kind]+=1
    if kind=='tree':
        while data:
            name,_,rest=data.partition(b'\0')
            scan(name.decode(errors='replace'),oid,'tree-entry')
            data=rest[20:]
        continue
    if path.endswith('.gz'):data=gzip.decompress(data)
    if b'\0' in data:stats['binary-strings-only']+=1
    text=data.decode(errors='replace')
    scan(text,oid,kind if kind in ('commit','tag') else path)
    if path.endswith('.jsonl'):
        for line in text.splitlines():
            try:wire=bytes.fromhex(json.loads(line).get('wire',''))
            except (ValueError,TypeError):continue
            scan(wire.decode(errors='replace'),oid,path+'#wire')
proc.stdin.close()
assert proc.wait()==0
refs=git('for-each-ref','--format=%(refname)').decode().splitlines()
for ref in refs:scan(ref,'ref','refname')
report=dict(head=git('rev-parse','HEAD').decode().strip(),refs=refs,counts=stats,
    scope='Reachable blobs, decompressed gzip, binary strings, trace wire, trees, ref names, commit and tag messages and identities.',
    limits='Pattern scan only. No OCR, no unreachable objects, no proof of absence. Review locations before release.',
    findings=hits)
pathlib.Path(sys.argv[1]).write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n')
print(stats,collections.Counter((h['kind'],h['category']) for h in hits))
if any(h['category']=='review' for h in hits):sys.exit(1)
