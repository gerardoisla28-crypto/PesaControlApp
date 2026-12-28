# Genera product-tile.png (solo el emblema, para login y barra lateral) a partir de product-logo.png.
# app.ico y product-logo.png (emblema + nombre, 1024 x 1024) son los archivos originales del diseño: no se generan aquí.
# Uso, desde esta carpeta: python generar_icono.py
from PIL import Image

TAMANO, MARGEN = 512, 8

logo = Image.open("product-logo.png").convert("RGBA")
alfa = logo.getchannel("A").point(lambda a: 255 if a > 16 else 0)
_, arriba, _, abajo = alfa.getbbox()

# El emblema termina en la primera fila vacía; debajo queda el nombre, que la pantalla ya escribe como texto.
corte = next((y for y in range(arriba, abajo) if alfa.crop((0, y, logo.width, y + 1)).getbbox() is None), abajo)
emblema = logo.crop(alfa.crop((0, 0, logo.width, corte)).getbbox())

util = TAMANO - 2 * MARGEN
escala = util / max(emblema.size)
emblema = emblema.resize((round(emblema.width * escala), round(emblema.height * escala)), Image.LANCZOS)
tile = Image.new("RGBA", (TAMANO, TAMANO), (0, 0, 0, 0))
tile.paste(emblema, ((TAMANO - emblema.width) // 2, (TAMANO - emblema.height) // 2))
tile.save("product-tile.png", optimize=True)
