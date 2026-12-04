import pymupdf, re
d = pymupdf.open("IS650P-简易手册.pdf")
for i in range(len(d)):
    t = d[i].get_text()
    if ("制动单元" in t) or ("制动电压" in t) or ("泄放" in t):
        print("=== PAGE", i+1, "===")
        for line in t.splitlines():
            if any(k in line for k in ("制动单元","制动电压","泄放","内置制动","BR")):
                print("   ", line.strip())
