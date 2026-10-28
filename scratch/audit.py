import sys, collections
import pymupdf

pdf = sys.argv[1] if len(sys.argv) > 1 else 'out-v3.pdf'
doc = pymupdf.open(pdf)

print(f"pages={doc.page_count}")
page = doc[0]
print("page size:", page.rect)

sizes = collections.Counter()
mins = []
maxs = []
issues = []

for pno, page in enumerate(doc, 1):
    pr = page.rect
    d = page.get_text("dict")
    blocks = [b for b in d["blocks"] if b.get("type") == 0]
    x0 = min((b["bbox"][0] for b in blocks), default=0)
    x1 = max((b["bbox"][2] for b in blocks), default=0)
    y0 = min((b["bbox"][1] for b in blocks), default=0)
    y1 = max((b["bbox"][3] for b in blocks), default=0)
    mins.append(x0)
    maxs.append(x1)

    for b in blocks:
        for line in b["lines"]:
            for s in line["spans"]:
                sizes[round(s["size"], 1)] += 1

    # overflow outside page
    for b in blocks:
        bx = b["bbox"]
        if bx[0] < 20 or bx[2] > pr.width - 20 or bx[3] > pr.height - 10 or bx[1] < 0:
            txt = b["lines"][0]["spans"][0]["text"][:50] if b["lines"] else ""
            issues.append((pno, "overflow", [round(v) for v in bx], txt))

    # headings orphaned at page bottom: bigger font as last visible content
    if blocks:
        last = max(blocks, key=lambda b: b["bbox"][3])
        lastsize = max((s["size"] for l in last["lines"] for s in l["spans"]), default=0)
        txt = " ".join(s["text"] for l in last["lines"] for s in l["spans"])[:60]
        if lastsize >= 12.5 and last["bbox"][3] > pr.height - 140:
            issues.append((pno, "orphan-heading", [round(v) for v in last["bbox"]], txt))

    # whitespace at bottom of page
    if y1 and pr.height - y1 > 200:
        issues.append((pno, "big-tail-gap", round(pr.height - y1), ""))

print("content x range:", round(min(mins)), "-", round(max(maxs)))
print("font sizes used:")
for s, c in sorted(sizes.items(), reverse=True):
    print(f"   {s:5} pt  x{c}")
print("issues:")
for i in issues:
    print("  ", i)
