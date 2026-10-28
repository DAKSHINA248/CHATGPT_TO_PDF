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

items = json.loads(json.loads('"' + ''.join(out) + '"'))

texts = [x for x in items if isinstance(x, str)]
joined = '\n'.join(texts)

ternary = re.findall(r'\{[^{}]*\?[^{}]*:[^{}]*\}', joined)
print('ternary expressions:', len(ternary))
for t in ternary[:10]:
    print('   ', t[:120])

print('radio tags:', joined.count('<radio '))
print('radio-group tags:', joined.count('<radio-group'))
print('button tags:', joined.count('<button'))
print('Entity tags:', joined.count('<Entity'))
print('Link tags:', joined.count('<Link'))
print('badge tags:', joined.count('<badge'))
print('title tags:', joined.count('<title'))
print('AsyncImage tags:', joined.count('<AsyncImage'))
print('icon tags:', joined.count('<icon'))
print('divider tags:', joined.count('<divider'))
print('{#if occurrences:', joined.count('{#if'))
print('{@body occurrences:', joined.count('{@body'))

question = re.findall(r'Question \d+:', joined)
print('Question N: labels:', len(question))
