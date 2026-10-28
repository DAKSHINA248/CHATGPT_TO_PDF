import sys
import pymupdf

pdf = sys.argv[1] if len(sys.argv) > 1 else 'out-v3.pdf'
doc = pymupdf.open(pdf)

print("== images ==")
for pno, page in enumerate(doc, 1):
    for info in page.get_image_info():
        r = pymupdf.Rect(info["bbox"])
        print(f" p{pno:2d} {r.width:6.1f} x {r.height:6.1f} pt  at x={r.x0:5.1f} y={r.y0:6.1f}")

print("== code cards (dark fills) ==")
for pno, page in enumerate(doc, 1):
    drawings = page.get_drawings()
    for d in drawings:
        f = d.get("fill")
        if not f:
            continue
        # dark navy / near-black
        if sum(f) < 0.8:
            r = d["rect"]
            if r.width > 200 and r.height > 10:
                # text inside
                inside = [b for b in page.get_text("dict")["blocks"] if b.get("type") == 0
                          and b["bbox"][1] >= r.y0 - 1 and b["bbox"][3] <= r.y1 + 1
                          and b["bbox"][0] >= r.x0 - 1 and b["bbox"][2] <= r.x1 + 1]
                if not inside:
                    print(f" p{pno:2d} rect {r.width:5.0f}x{r.height:5.0f} at y={r.y0:6.1f} fill={[round(c,2) for c in f]} (no text)")
                    continue
                ty0 = min(b["bbox"][1] for b in inside)
                ty1 = max(b["bbox"][3] for b in inside)
                print(f" p{pno:2d} card {r.width:5.0f}x{r.height:5.0f} y={r.y0:6.1f} "
                      f"padTop={ty0-r.y0:5.1f} padBottom={r.y1-ty1:5.1f} textH={ty1-ty0:5.1f} fill={[round(c,2) for c in f]}")
