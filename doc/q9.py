import pymupdf
d = pymupdf.open("IS650P-简易手册.pdf")
t = d[187].get_text() + d[188].get_text()
print(t[:3500])
