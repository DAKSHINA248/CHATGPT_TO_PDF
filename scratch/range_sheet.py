import os, sys, shutil
import pymupdf

pdf = sys.argv[1]
start = int(sys.argv[2])
end = int(sys.argv[3])
outdir = sys.argv[4]
per_row = int(sys.argv[5]) if len(sys.argv) > 5 else 3
thumb_w = int(sys.argv[6]) if len(sys.argv) > 6 else 210
zoom = float(sys.argv[7]) if len(sys.argv) > 7 else 1.5

if os.path.isdir(outdir):
    shutil.rmtree(outdir)
os.makedirs(outdir, exist_ok=True)

doc = pymupdf.open(pdf)
cells = []
for i in range(start, min(end, doc.page_count) + 1):
    pix = doc[i - 1].get_pixmap(matrix=pymupdf.Matrix(zoom, zoom))
    name = f'p{i:02d}.png'
    pix.save(os.path.join(outdir, name))
    cells.append(f'<figure><img src="{name}" width="{thumb_w}"><figcaption>p{i}</figcaption></figure>')

html = """<!doctype html><meta charset="utf-8"><style>
body{background:#5a5a5a;margin:0;padding:6px;font:11px system-ui}
.grid{display:flex;flex-wrap:wrap;gap:6px}
figure{margin:0;background:#222;padding:2px}
figure img{display:block;background:#fff;height:auto}
figcaption{color:#9fe;text-align:center;font-size:10px;padding-top:1px}
</style><div class="grid">%s</div>""" % ''.join(cells)

open(os.path.join(outdir, 'index.html'), 'w', encoding='utf-8').write(html)
print(f'{len(cells)} pages -> {outdir}/index.html')
