import re
import io
import json

BS = chr(92)
html = io.open('scratch/share-target.html', encoding='utf-8').read()
matches = list(re.finditer(r'streamController\.enqueue\(', html))
m = matches[0]
i = m.end()
while html[i].isspace():
    i += 1

assert html[i] == '"'
out = []
j = i + 1
while j < len(html):
    c = html[j]
    if c == BS:
        out.append(html[j:j + 2])
        j += 2
        continue
    if c == '"':
        break
    out.append(c)
    j += 1

literal = ''.join(out)
print('literal len', len(literal), 'next chars', repr(html[j:j + 60]))

s = json.loads('"' + literal + '"')
print('decoded len', len(s))

arr = json.loads(s)
print('array len', len(arr))

print('linear_conversation:', s.count('linear_conversation'))
print('mapping:', s.count('mapping'))
print('model_dil_v2:', s.count('model_dil_v2'))
print('AsyncImage:', s.count('AsyncImage'))

# Where does the conversation live?
for idx, item in enumerate(arr):
    if isinstance(item, dict):
        for key, value in item.items():
            if isinstance(value, str) and ('conversation' in value or 'mapping' in value):
                print('  obj', idx, 'key', key, '->', value)
    if isinstance(item, str) and item in ('linear_conversation', 'mapping'):
        print('  keyname', idx, item)
