import pymupdf
d = pymupdf.open("IS650P-简易手册.pdf")
for p in range(168, 176):
    t = d[p].get_text()
    if "H02 2" in t or "制动电阻" in t or "H02 3" in t:
        print("=== PAGE", p+1, "===")
        print(t)
