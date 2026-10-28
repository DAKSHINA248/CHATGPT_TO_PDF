import re
import sys
import zlib

path = sys.argv[1] if len(sys.argv) > 1 else 'scratch/out-target.pdf'
data = open(path, 'rb').read()

print(f'file: {path} ({len(data)} bytes)')

# Page objects
pages = len(re.findall(rb'/Type\s*/Page[^s]', data))
print('page objects:', pages)

# Image XObjects
images = len(re.findall(rb'/Subtype\s*/Image', data))
print('image xobjects:', images)

# Image sizes
for match in re.finditer(rb'/Subtype\s*/Image[^>]*?/Width\s+(\d+)[^>]*?/Height\s+(\d+)', data):
    print('  image', match.group(1).decode(), 'x', match.group(2).decode())

# Per-page image usage: count "/ImageN Do" occurrences per content stream
stream_count = 0
drawn = 0
for match in re.finditer(rb'stream\r?\n', data):
    start = match.end()
    end = data.find(b'endstream', start)
    if end < 0:
        continue
    raw = data[start:end]
    try:
        content = zlib.decompress(raw)
    except Exception:
        continue
    stream_count += 1
    drawn += len(re.findall(rb'/Image\d+\s+Do', content))

print('content streams:', stream_count, 'image draw ops:', drawn)

# Check embedded file names (no external file references)
print('external file refs:', len(re.findall(rb'/F\s*\(', data)))
