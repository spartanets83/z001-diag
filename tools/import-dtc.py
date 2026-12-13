"""Offline import. Pass the OBDex checkout and the path to P4 docs/did-map.csv. Requires PyYAML."""
import csv
import json
from pathlib import Path
import re
import sys
import yaml

root = Path('data/dtc')
def read(path):
    with path.open(encoding='utf-8') as stream:
        return yaml.load(stream,Loader=getattr(yaml,"CSafeLoader",yaml.SafeLoader))

def save(name, rows):
    def scalar(value):
        return json.dumps(value,ensure_ascii=False)
    lines = []
    for row in rows:
        for i,(key,value) in enumerate(row.items()):
            lines.append(('- ' if not i else ' ') + (' ' if i else '') + key + ': ' + scalar(value))
    (root/name).write_text('\n'.join(lines)+'\n',encoding='utf-8')

old = {row['code']:row for row in read(root/'generic.yaml')}
entries = {}
checkout = Path(sys.argv[1])
assert 'CC0 1.0' in (checkout/'LICENSE-DATA').read_text(encoding='utf-8')
for file in sorted((checkout/'data/generic').glob('*.yaml')):
    for entry in read(file):
        code = entry['code']
        if code in entries or not re.fullmatch('[PCBU][0-3][0-9A-F]{3}',code):
            raise ValueError(code)
        if code not in old or old[code]['en'] != entry['title']['en']:
            raise ValueError(f'Translate and review {code} before importing')
        entries[code] = old[code]
if set(entries)!=set(old):
    raise ValueError('Missing codes')
hints = {}
with open(sys.argv[2],encoding='utf-8') as stream:
    for row in csv.DictReader(stream):
        if row['status']!='ok':
            continue
        key = row['module']+'-'+row['did']
        if key in hints or not re.fullmatch('[0-9A-F]{4}-[0-9A-F]{4}',key):
            raise ValueError(key)
        hints[key] = dict(id=key,module='0x'+row['module'],did=row['did'],length=int(row['length_bytes']),
                          status='provisional',source='polestar4-doip')
if not hints:
    raise ValueError('Empty map')
save('generic.yaml',entries.values())
save('p4-lengths.yaml',hints.values())
