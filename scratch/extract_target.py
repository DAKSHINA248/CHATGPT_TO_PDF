import json, re

html = open('scratch/share-target.html', encoding='utf-8').read()


def extract_js_string(s, i):
    # s[i] == '"'; scan to matching unescaped closing quote
    out = []
    j = i + 1
    BS = chr(92)
    while j < len(s):
        c = s[j]
        if c == BS:
            out.append(s[j:j + 2])
            j += 2
            continue
        if c == '"':
            break
        out.append(c)
        j += 1
    return ''.join(out), j


idxs = [m.end() for m in re.finditer(r'streamController\.enqueue\(', html)]
print('enqueue count:', len(idxs))

for k, idx in enumerate(idxs):
    while idx < len(html) and html[idx].isspace():
        idx += 1
    if idx >= len(html):
        continue
    raw = None
    if html[idx] == '"':
        lit, _ = extract_js_string(html, idx)
        try:
            raw = json.loads('"' + lit + '"')
        except Exception as e:
            print(k, 'string decode fail', e)
            continue
    elif html[idx] == '[':
        depth = 0
        j = idx
        instr = False
        esc = False
        BS = chr(92)
        while j < len(html):
            c = html[j]
            if instr:
                if esc:
                    esc = False
                elif c == BS:
                    esc = True
                elif c == '"':
                    instr = False
            else:
                if c == '"':
                    instr = True
                elif c in '[{':
                    depth += 1
                elif c in ']}':
                    depth -= 1
                    if depth == 0:
                        j += 1
                        break
            j += 1
        raw = html[idx:j]
    if raw is None:
        print(k, 'no payload')
        continue
    try:
        payload = json.loads(raw) if isinstance(raw, str) else raw
    except Exception as e:
        print(k, 'json fail', e)
        continue
    open(f'scratch/payload{k}.json', 'w', encoding='utf-8').write(json.dumps(payload, indent=1))
    print(k, 'type', type(payload).__name__, 'len', len(payload) if hasattr(payload, '__len__') else '')
