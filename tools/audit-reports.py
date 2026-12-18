"""Inspect the synthetic E-22 files with Poppler and scan uncompressed PDF streams."""
import base64
import html
import re
import subprocess
import sys
import zlib
from pathlib import Path

folder = Path(sys.argv[1])
vin = 'XXX001AW0RS000001'
secrets = [vin, 'XXX001AW0RS999999', 'SIM-VGM-', 'SIM-SRS-', 'owner@example.invalid',
           'Guest Phone', 'Test Guest WiFi', '55.75123', '37.61845', '123456789012345',
           '02:00:00:11:22:33', '02-00-00-11-22-33', 'FAKEUSER', '59.934280', '30.335099']


def tool(name, *args):
    return subprocess.check_output([name, *args])


def inspect(path, level, title):
    raw = path.read_bytes()
    parts = [raw, path.name.encode()]
    count = 0
    if path.suffix == '.pdf':
        content = tool('pdftotext', '-layout', path, '-')
        info = tool('pdfinfo', path)
        parts.extend([info, tool('pdfinfo', '-meta', path)])
        assert title.encode() in info and b'Z001 Diag' in info
        assert b'EmbeddedFiles' not in raw and b'/JavaScript' not in raw
        assert b'Inter' in tool('pdffonts', path)
        for item in re.finditer(rb'<<(.*?)>>\s*stream\r?\n(.*?)\r?\nendstream', raw, re.S):
            length = int(re.findall(rb'/Length\s+(\d+)', item[1])[-1])
            data = raw[item.start(2):item.start(2)+length]
            if b'/FlateDecode' in item[1]:
                # PDFsharp emits a zlib header and raw deflate without an Adler trailer.
                data = zlib.decompress(data[2:], -15)
                count += 1
            parts.append(data)
        assert count > 0
    else:
        assert not re.search(rb'<(script|iframe|img|input|object|link)\b', raw, re.I)
        content = html.unescape(raw.decode()).encode()
    parts.append(content)
    for marker in [title, 'P0AA6-1C', '#192', 'SOC_DHU', 'SRS', 'DD01']:
        assert marker.encode() in content, (path, marker)
    if level == 'Full':
        assert vin.encode() in content
    else:
        assert (vin[:11].encode() in content) == (level == 'Masked')
        combined = b'\n'.join(parts)
        for token in secrets:
            b = token.encode()
            for value in [b, token.encode('utf-16le'), token.encode('utf-16be'),
                          b.hex().encode(), b.hex().upper().encode(), base64.b64encode(b)]:
                assert value not in combined, (path, 'private data')
    print(path.name, len(raw), 'bytes,', count, 'compressed streams, OK')


for language, heading in [('ru', 'Диагностический отчёт'), ('en', 'Diagnostic report')]:
    for mode in ['Full', 'Masked', 'Anonymous']:
        for suffix in ['pdf', 'html']:
            inspect(folder / f'Z001-{language}-{mode}.{suffix}', mode, heading)
