import pymupdf
d = pymupdf.open("IS650P-简易手册.pdf")
for p in range(175, 190):
    t = d[p].get_text()
    if "H0B" in t:
        print("=== PAGE", p+1, "===")
        print(t)
        print()
