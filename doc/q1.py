import pymupdf
d = pymupdf.open("IS650P-简易手册.pdf")
for i in range(len(d)):
    t = d[i].get_text()
    if "H02-2" in t and ("制动" in t):
        print("=== PAGE", i+1, "===")
        print(t[:2500])
