import os, sys, shutil
import pymupdf

pdf = sys.argv[1]
pages = [int(p) for p in sys.argv[2].split(',')] if len(sys.argv) > 2 else [1]
zoom = float(sys.argv[3]) if len(sys.argv) > 3 else 2.0

outdir = os.path.join(os.path.dirname(os.path.abspath(pdf)), 'view')
if os.path.isdir(outdir):
    shutil.rmtree(outdir)
os.makedirs(outdir, exist_ok=True)

doc = pymupdf.open(pdf)
imgs = []
for p in pages:
    if p < 1 or p > doc.page_count:
        continue
    pix = doc[p - 1].get_pixmap(matrix=pymupdf.Matrix(zoom, zoom))
    name = f'p{p}.png'
    pix.save(os.path.join(outdir, name))
    imgs.append(f'<figure><img src="{name}"><figcaption>page {p}</figcaption></figure>')

html = """<!doctype html><meta charset="utf-8"><style>
body{background:#4a4a4a;margin:0;padding:8px;font:12px system-ui}
.flex{display:flex;flex-wrap:wrap;gap:10px}
figure{margin:0;background:#111;padding:4px}
img{display:block}
figcaption{color:#9fe;text-align:center;font-size:12px;padding-top:3px}
</style><div class="flex">%s</div>""" % ''.join(imgs)

open(os.path.join(outdir, 'index.html'), 'w', encoding='utf-8').write(html)
print(f'{len(imgs)} page(s) -> view/index.html')
