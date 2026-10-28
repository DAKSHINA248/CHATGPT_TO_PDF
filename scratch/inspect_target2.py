import re
import io
import json

BS = chr(92)
html = io.open('scratch/share-target.html', encoding='utf-8').read()
m = list(re.finditer(r'streamController\.enqueue\(', html))[0]
i = m.end()
while html[i].isspace():
    i += 1

out = []
j = i + 1
while j < len(html):
    c = html[j]
    if c == BS:
        out.append(html[j:j + 2]); j += 2; continue
    if c == '"':
        break
    out.append(c); j += 1

arr = json.loads(json.loads('"' + ''.join(out) + '"'))


def keyname(prop):
    if prop.startswith('_'):
        try:
            idx = int(prop[1:])
        except ValueError:
            return prop
        if 0 <= idx < len(arr) and isinstance(arr[idx], str):
            return arr[idx]
    return prop


for idx, item in enumerate(arr):
    if isinstance(item, dict):
        for key, value in item.items():
            kn = keyname(key)
            if kn in ('linear_conversation', 'mapping', 'current_node'):
                target = arr[value] if isinstance(value, int) and 0 <= value < len(arr) else None
                kind = type(target).__name__
                detail = ''
                if isinstance(target, list):
                    detail = f'len={len(target)} first={target[:3]}'
                elif isinstance(target, dict):
                    detail = f'keys={list(target.items())[:3]}'
                print(f'item {idx}: key {kn} -> ref {value} ({kind}) {detail}')

print('---- item types histogram')
from collections import Counter
print(Counter(type(x).__name__ for x in arr))
