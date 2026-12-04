import pymupdf
d = pymupdf.open("IS650P-简易手册.pdf")
for p in range(143, 152):
    t = d[p].get_text()
    if "400" in t and ("压" in t):
        print("=== PAGE", p+1, "===")
        print(t[:3500])
