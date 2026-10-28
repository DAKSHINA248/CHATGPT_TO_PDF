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


def keyname(prop):
    if isinstance(prop, str) and prop.startswith('_'):
        try:
            idx = int(prop[1:])
        except ValueError:
            return prop
        if 0 <= idx < len(items) and isinstance(items[idx], str):
            return items[idx]
    return prop


def prop(obj_idx, name):
    if not (0 <= obj_idx < len(items)) or not isinstance(items[obj_idx], dict):
        return None
    for key, value in items[obj_idx].items():
        if keyname(key) == name:
            return value
    return None


def get_string(idx):
    if isinstance(idx, int) and 0 <= idx < len(items) and isinstance(items[idx], str):
        return items[idx]
    return None


# find linear_conversation
lin = None
for idx, item in enumerate(items):
    if isinstance(item, dict):
        v = prop(idx, 'linear_conversation')
        if isinstance(v, int):
            lin = items[v]
            break

print('linear nodes:', len(lin))

for node_ref in lin[:4]:
    msg_ref = prop(node_ref, 'message') or node_ref
    role = None
    author_ref = prop(msg_ref, 'author')
    if isinstance(author_ref, int):
        role_ref = prop(author_ref, 'role')
        role = get_string(role_ref)
    content_ref = prop(msg_ref, 'content')
    parts = None
    if isinstance(content_ref, int):
        parts_ref = prop(content_ref, 'parts')
        if isinstance(parts_ref, int) and isinstance(items[parts_ref], list):
            parts = items[parts_ref]
    print(' node', node_ref, 'msg', msg_ref, 'role', role, 'content', content_ref,
          'parts count', len(parts) if parts else None)

# metadata / dil presence for the first assistant message
for node_ref in lin:
    msg_ref = prop(node_ref, 'message') or node_ref
    meta_ref = prop(msg_ref, 'metadata')
    if isinstance(meta_ref, int):
        dil_ref = prop(meta_ref, 'model_dil_v2')
        if isinstance(dil_ref, int):
            code_ref = prop(dil_ref, 'code')
            const_ref = prop(dil_ref, 'constants')
            app_ref = prop(dil_ref, 'appData')
            print(' DIL at node', node_ref, 'code', code_ref, 'constants', const_ref, 'appData', app_ref,
                  'code len', len(get_string(code_ref) or ''))
            break
