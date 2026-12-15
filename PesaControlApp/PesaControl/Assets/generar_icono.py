# Genera app.ico, product-tile.png y product-logo.png (paleta WeighTruck: índigo + turquesa).
# Uso: python generar_icono.py <carpeta_salida>
from PIL import Image, ImageDraw
import sys
S=2; N=1024*S
def s(v): return int(v*S)
NAVY_T=(0x3A,0x3E,0x80); NAVY_B=(0x1E,0x20,0x47); ORANGE=(0x4F,0xC3,0xE3); WHITE=(255,255,255); DARK=(0x1B,0x1E,0x25)
def draw(tile=True):
    img=Image.new("RGBA",(N,N),(0,0,0,0))
    # gradient bg in rounded square
    grad=Image.new("RGBA",(N,N))
    gd=ImageDraw.Draw(grad)
    for y in range(N):
        t=y/N; c=tuple(int(NAVY_T[i]*(1-t)+NAVY_B[i]*t) for i in range(3))+(255,)
        gd.line([(0,y),(N,y)],fill=c)
    mask=Image.new("L",(N,N),0)
    m=s(24) if tile else 0
    ImageDraw.Draw(mask).rounded_rectangle([m,m,N-m,N-m],radius=s(210),fill=255)
    img.paste(grad,(0,0),mask)
    d=ImageDraw.Draw(img)
    # platform + feet
    d.rounded_rectangle([s(130),s(708),s(894),s(760)],radius=s(18),fill=ORANGE)
    for x in (190,770):
        d.rounded_rectangle([s(x),s(752),s(x+64),s(800)],radius=s(8),fill=ORANGE)
    # trailer box
    d.rounded_rectangle([s(170),s(330),s(600),s(615)],radius=s(34),fill=WHITE)
    d.rectangle([s(170),s(468),s(600),s(504)],fill=ORANGE)
    # cab
    d.polygon([(s(618),s(615)),(s(618),s(400)),(s(735),s(400)),(s(810),s(478)),(s(852),s(490)),(s(852),s(615))],fill=WHITE)
    d.polygon([(s(652),s(428)),(s(722),s(428)),(s(782),s(488)),(s(652),s(488))],fill=DARK)
    # chassis
    d.rounded_rectangle([s(170),s(600),s(852),s(640)],radius=s(10),fill=WHITE)
    # wheels
    for cx in (285,500,745):
        cy=652; r=54
        d.ellipse([s(cx-r-10),s(cy-r-10),s(cx+r+10),s(cy+r+10)],fill=NAVY_B)
        d.ellipse([s(cx-r),s(cy-r),s(cx+r),s(cy+r)],fill=WHITE)
        d.ellipse([s(cx-22),s(cy-22),s(cx+22),s(cy+22)],fill=DARK)
    return img.resize((1024,1024),Image.LANCZOS)
out=sys.argv[1]
big=draw()
big.save(f"{out}/icon-1024.png")
big.resize((512,512),Image.LANCZOS).save(f"{out}/product-tile.png")
big.resize((512,512),Image.LANCZOS).save(f"{out}/product-logo.png")
big.save(f"{out}/app.ico",sizes=[(16,16),(24,24),(32,32),(48,48),(64,64),(128,128),(256,256)])
for z in (16,32,48):
    big.resize((z,z),Image.LANCZOS).resize((z*8,z*8),Image.NEAREST).save(f"{out}/preview-{z}.png")
