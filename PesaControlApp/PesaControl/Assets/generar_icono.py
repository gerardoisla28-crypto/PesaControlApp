# Genera, a partir de product-logo.png (emblema + nombre, original del diseño, 1024 x 1024):
#   product-tile.png  solo el emblema, para login y barra lateral
#   app.ico           reemplaza los tamaños de 16 a 48 px por el emblema sobre un círculo blanco, porque ahí el nombre
#                     no se lee y el azul marino se pierde en una barra de tareas oscura; de 64 px en adelante
#                     conserva las imágenes originales del diseño
# Uso, desde esta carpeta: python generar_icono.py
import io
import struct

from PIL import Image, ImageDraw

TAMANO, MARGEN = 512, 8
CHICOS = (16, 20, 24, 32, 40, 48)


def recortar_emblema():
    logo = Image.open("product-logo.png").convert("RGBA")
    alfa = logo.getchannel("A").point(lambda a: 255 if a > 16 else 0)
    _, arriba, _, abajo = alfa.getbbox()
    # El emblema termina en la primera fila vacía; debajo queda el nombre.
    corte = next((y for y in range(arriba, abajo) if alfa.crop((0, y, logo.width, y + 1)).getbbox() is None), abajo)
    return logo.crop(alfa.crop((0, 0, logo.width, corte)).getbbox())


def centrar(emblema, tamano, margen, fondo=None):
    lienzo = fondo or Image.new("RGBA", (tamano, tamano), (0, 0, 0, 0))
    escala = (tamano - 2 * margen) / max(emblema.size)
    chico = emblema.resize((round(emblema.width * escala), round(emblema.height * escala)), Image.LANCZOS)
    lienzo.alpha_composite(chico, ((tamano - chico.width) // 2, (tamano - chico.height) // 2))
    return lienzo


def con_circulo_blanco(emblema, tamano):
    # Se dibuja grande y se reduce para que los bordes queden suaves; el borde blanco separa el aro del fondo.
    grande = 1024
    fondo = Image.new("RGBA", (grande, grande), (255, 255, 255, 0))
    ImageDraw.Draw(fondo).ellipse([0, 0, grande - 1, grande - 1], fill=(255, 255, 255, 255))
    return centrar(emblema, grande, 40, fondo).resize((tamano, tamano), Image.LANCZOS)


def leer_ico(ruta):
    datos = open(ruta, "rb").read()
    imagenes = {}
    for i in range(struct.unpack_from("<H", datos, 4)[0]):
        ancho, *_, largo, inicio = struct.unpack_from("<BBBBHHII", datos, 6 + 16 * i)
        imagenes[ancho or 256] = datos[inicio:inicio + largo]
    return imagenes


def escribir_ico(ruta, imagenes):
    cabecera, cuerpo = struct.pack("<HHH", 0, 1, len(imagenes)), b""
    for tamano, png in sorted(imagenes.items()):
        inicio = 6 + 16 * len(imagenes) + len(cuerpo)
        cabecera += struct.pack("<BBBBHHII", tamano % 256, tamano % 256, 0, 0, 1, 32, len(png), inicio)
        cuerpo += png
    open(ruta, "wb").write(cabecera + cuerpo)


emblema = recortar_emblema()
centrar(emblema, TAMANO, MARGEN).save("product-tile.png", optimize=True)

icono = leer_ico("app.ico")
for tamano in CHICOS:
    png = io.BytesIO()
    con_circulo_blanco(emblema, tamano).save(png, "PNG")
    icono[tamano] = png.getvalue()
escribir_ico("app.ico", icono)
