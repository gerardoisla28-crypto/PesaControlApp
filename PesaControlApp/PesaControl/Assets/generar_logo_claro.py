# Crea pm7-logo.png (recortado) y pm7-logo-light.png (texto blanco, para fondos oscuros).
# Uso: python generar_logo_claro.py <logo_original.png> <carpeta_salida>
from PIL import Image
import sys
src,out=sys.argv[1],sys.argv[2]
im=Image.open(src).convert("RGBA")
im=im.crop(im.getbbox())
im.save(f"{out}/pm7-logo.png")
px=im.load(); w,h=im.size
lt=im.copy(); lp=lt.load()
for y in range(h):
    for x in range(w):
        r,g,b,a=px[x,y]
        if a==0: continue
        if b>r+25:   # azul marino del texto -> blanco
            lp[x,y]=(255,255,255,a)
        else:        # gris de la tuerca -> gris claro
            lp[x,y]=(190,194,204,a)
lt.save(f"{out}/pm7-logo-light.png")
print(im.size)
