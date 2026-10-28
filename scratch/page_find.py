import sys
import io

path = sys.argv[1] if len(sys.argv) > 1 else 'scratch/out-target.txt'
text = io.open(path, encoding='utf-8', errors='replace').read()
pages = text.split('\f')

needles = sys.argv[2:] or [
    'Image unavailable',
    'Python virtual machine',
    'Compiler',
    'Automation',
    'Correct answer',
    'Check answers',
    'You write source code',
    'Python source code',
    'bytecode',
    'Guido van Rossum',
]

for needle in needles:
    hits = [i + 1 for i, page in enumerate(pages) if needle in page]
    print(f'{needle!r}: pages {hits}')
