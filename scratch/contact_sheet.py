import os, sys, glob, shutil
import pymupdf

pdf = sys.argv[1] if len(sys.argv) > 1 else 'out-v3.pdf'
outdir = sys.argv[2] if len(sys.argv) > 2 else 'sheet'
thumb_w = int(sys.argv[3]) if len(sys.argv) > 3 else 240
zoom = float(sys.argv[4]) if len(sys.argv) > 4 else 1.6

if os.path.isdir(outdir):
    shutil.rmtree(outdir)
os.makedirs(outdir, exist_ok=True)

doc = pymupdf.open(pdf)
cells = []
for i, page in enumerate(doc, 1):
    pix = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom))
    name = f'page-{i:02d}.png'
    pix.save(os.path.join(outdir, name))
    cells.append(f'<figure><img src="{name}" width="{thumb_w}"><figcaption>p{i}</figcaption></figure>')

html = """<!doctype html><meta charset="utf-8"><style>
body{background:#5a5a5a;margin:0;padding:10px;font:12px system-ui}
.grid{display:flex;flex-wrap:wrap;gap:8px}
figure{margin:0;background:#222;padding:3px;border-radius:4px}
figure img{display:block;background:#fff}
figcaption{color:#9fe;text-align:center;font-size:11px;padding-top:2px}
</style><div class="grid">%s</div>""" % ''.join(cells)

open(os.path.join(outdir, 'index.html'), 'w', encoding='utf-8').write(html)
print(f'{len(cells)} pages -> {outdir}/index.html')
