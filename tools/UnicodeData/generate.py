"""Run from the root with CPython 3.13 and the Unicode 15.1 NormalizationTest.txt.

python -I tools/UnicodeData/generate.py path/to/NormalizationTest.txt
https://www.unicode.org/Public/15.1.0/ucd/NormalizationTest.txt
"""
import hashlib
from pathlib import Path
import struct
import sys
import unicodedata as u
import zlib

assert sys.version_info[:2] == (3, 13) and u.unidata_version == '15.1.0'
text = Path('src/Lokad.Lython/Runtime/Text')
forms = ['NFC', 'NFD', 'NFKC', 'NFKD']
properties = hashlib.sha256()
normalization = [hashlib.sha256() for _ in forms]
entries = {}
pairs = []
ideographs = []
for cp in range(0x110000):
    if 0xD800 <= cp <= 0xDFFF:
        continue
    ch = chr(cp)
    category = u.category(ch)
    ccc = u.combining(ch)
    numeric = u.numeric(ch, -1.0)
    properties.update(struct.pack('<2sBbbd', category.encode(), ccc,
                                  u.decimal(ch, -1), u.digit(ch, -1), numeric))
    if category == 'Lo' and numeric != -1:
        ideographs.append((cp, numeric))
    results = [u.normalize(form, ch) for form in forms]
    for digest, result in zip(normalization, results):
        digest.update(result.encode() + b'\0')
    # Hangul uses the algorithmic mappings in the runtime.
    if 0xAC00 <= cp < 0xD7A4:
        continue
    raw = u.decomposition(ch).split()
    if not raw and not ccc:
        continue
    if len(raw) == 2 and not raw[0].startswith('<') and results[0] == ch:
        pairs.append((*[int(n, 16) for n in raw], cp))
    mask = sum(1 << i for i, result in enumerate(results) if result != ch)
    entries[cp] = (ccc, mask, results[1], results[3])

# A second component may compose even if its own decomposition is empty.
seconds = {b for _, b, _ in pairs}
for cp in seconds:
    entries.setdefault(cp, (0, 0, chr(cp), chr(cp)))
def varint(value):
    while value >= 128:
        data.append(128 | (value & 127))
        value >>= 7
    data.append(value)


data = bytearray(struct.pack('<iii', len(entries), len(pairs), len(ideographs)))
previous = 0
for cp, (ccc, mask, nfd, nfkd) in sorted(entries.items()):
    a = '' if nfd == chr(cp) else nfd
    b = '' if nfkd == nfd else nfkd
    varint(cp - previous)
    previous = cp
    data.extend((ccc, mask | (16 if cp in seconds else 0), len(a), len(b)))
    for ch in a + b:
        varint(ord(ch))
for pair in pairs:
    for cp in pair:
        varint(cp)
for item in ideographs:
    data.extend(struct.pack('<id', *item))
(text / 'Data/unicode15.1.z').write_bytes(zlib.compress(data, 9))

# Independent test inputs and expected results, never packaged.
vectors = Path(sys.argv[1]).read_bytes()
assert hashlib.sha256(vectors).hexdigest() == '871238e37e3be0696ec2bd0891119a041b052da1a84485eda05a5438724b223e'
rows = []
for line in vectors.decode().splitlines():
    if not line or line.startswith(('#', '@')):
        continue
    columns = [''.join(chr(int(n, 16)) for n in col.split()) for col in line.split(';')[:5]]
    assert all(not set(col).intersection('\t\r\n') for col in columns)
    rows.append('\t'.join(columns))
fixtures = Path('tests/Lokad.Lython.Tests/Fixtures')
(fixtures / 'NormalizationTest-15.1.z').write_bytes(zlib.compress('\n'.join(rows).encode(), 9))
for digest in [properties, *normalization]:
    print(digest.hexdigest().upper())
