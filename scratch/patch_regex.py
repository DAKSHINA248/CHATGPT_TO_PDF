import io

p = 'Backend/ChatGptToPdf.API/Services/Helpers/ChatGptContentParser.cs'
s = io.open(p, encoding='utf-8', newline='').read()

stray = '                \\1'
assert s.count(stray) == 1, s.count(stray)
s = s.replace(stray, '                var body = tag[..^1].TrimEnd();', 1)

io.open(p, 'w', encoding='utf-8', newline='').write(s)
print('ok')
