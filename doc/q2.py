import pymupdf, re
d = pymupdf.open("IS650P-简易手册.pdf")
for i in range(len(d)):
    t = d[i].get_text()
    if re.search(r"H02-2[1-7]", t):
        print("=== PAGE", i+1, "===")
        idx = t.find("H02-2")
        print(t[max(0,idx-300):idx+2200])
