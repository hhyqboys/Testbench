import pymupdf
d = pymupdf.open("IS650P-简易手册.pdf")
for p in range(166, 173):
    t = d[p].get_text()
    if "H02" in t:
        print("=== PAGE", p+1, "===")
        print(t[:3000])
