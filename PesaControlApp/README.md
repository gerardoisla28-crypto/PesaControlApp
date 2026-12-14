# PesaControl

Aplicación de escritorio (WPF, .NET 10, Windows) para estaciones de pesaje de camiones: lectura de báscula, cámaras y DVR, control de barrera y semáforo, y emisión de tickets numerados.

## Características

- **Pesaje**: lectura de básculas por puerto serie (RS232/RS485/USB) o Modbus RTU/TCP. Protocolos Sensocar A12, Sensoc y autodetección, más un simulador para pruebas.
- **Control de acceso**: barrera con servo y semáforo con relés, mediante un Arduino (sketch en [arduino/](arduino/)) o Modbus.
- **Cámaras**: RTSP/USB y DVR Dahua, con fotos asociadas a cada pesaje.
- **Tickets**: impresión en térmicas ESC/POS o en impresoras de Windows, numerados por puesto (`CÓDIGO-AAAA-MM-NNNN`).
- **Registros y reportes**: filtros, gráficos, exportación a Excel y PDF.
- **Multi-puesto**: intercambio de pesajes entre puestos mediante archivos zip, con fusión sin borrar datos.
- **Usuarios y roles**: SuperAdmin, Admin, Operator y Viewer, con contraseñas protegidas con Argon2id.
- **Datos**: SQLite como almacén local de cada puesto. PostgreSQL como servidor central está previsto y aún no se usa en la app.

## Requisitos

- Windows 10/11 de 64 bits.
- [SDK de .NET 10](https://dotnet.microsoft.com/download).
- Opcional: báscula, Arduino, cámaras o DVR. Para probar sin hardware, usa el [modo demostración](DEMO.md).

Los requisitos de instalación en el cliente (equipo, red, servidor) están en [REQUISITOS_CLIENTE.md](REQUISITOS_CLIENTE.md).

## Primeros pasos

```powershell
dotnet tool restore                                    # instala dotnet-ef
dotnet build ./PesaControl/PesaControl.slnx
dotnet run --project ./PesaControl/PesaControl.UI.csproj
```

En el primer arranque la app crea el SuperAdmin (contraseña propia de al menos 14 caracteres; no hay contraseña de fábrica) y pide el código de puesto (1 a 4 caracteres). Desde el SuperAdmin se crean el Admin y los demás usuarios en Usuarios. Una base anterior que tiene usuarios pero ningún SuperAdmin lo pide una sola vez al arrancar. No se puede quitar el rol, desactivar ni eliminar al último SuperAdmin activo. Como alternativa, el SuperAdmin inicial se puede crear por consola:

```powershell
dotnet run --project ./PesaControl.Provisioner
```

### Demostración sin hardware

```powershell
.\run-demo.ps1          # abre la demo con datos ficticios y báscula simulada
.\run-demo.ps1 -Reset   # la recrea con fechas al día
```

Más detalle en [DEMO.md](DEMO.md).

## Configuración

| Variable | Uso |
|---|---|
| `PESACONTROL_DB_PATH` | Ruta de la base SQLite. Por defecto `%LocalAppData%\PesaControl\pesacontrol.db`. |
| `PESACONTROL_PHOTOS_PATH` | Carpeta de las fotos de cámaras. |
| `PESACONTROL_DB` | Cadena de conexión a PostgreSQL (alternativa: `dbsettings.json`). |

## Estructura del repositorio

| Directorio | Contenido |
|---|---|
| `PesaControl/` | Aplicación WPF (`PesaControl.UI`) y la solución `PesaControl.slnx`. |
| `PesaControl.core/` | Modelos, protocolos, dispositivos y seguridad. |
| `PesaControl.data/` | EF Core (SQLite y PostgreSQL), repositorios, importación y exportación. |
| `PesaControl.Provisioner/` | Consola para crear el SuperAdmin inicial. |
| `SerialTest/` | Consola de prueba del puerto serie. |
| `arduino/` | Sketch para la barrera y el semáforo (9600 baud). |

## Documentación

- [CLAUDE.md](CLAUDE.md) y [PesaControl/AGENTS.md](PesaControl/AGENTS.md): arquitectura y notas para desarrollo.
- [PLAN_MEJORAS.md](PLAN_MEJORAS.md): estado y plan hacia la versión comercial.
- [REQUISITOS_CLIENTE.md](REQUISITOS_CLIENTE.md): requisitos de instalación.
- [COMPARATIVA_TRAZMET.md](COMPARATIVA_TRAZMET.md): comparativa con otro producto.
- [DEMO.md](DEMO.md): modo demostración.

## Pruebas

El proyecto no tiene pruebas automáticas; los cambios se verifican compilando y probando a mano.
