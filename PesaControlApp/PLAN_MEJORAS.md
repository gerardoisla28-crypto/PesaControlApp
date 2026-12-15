# Plan de mejoras de PesaControl (versión comercial)

Objetivo: dejar PesaControl terminado y estable para empezar a venderlo, tomando como referencia lo que ya tiene Weight-Trak.

> Basado en la estructura de archivos y búsquedas puntuales (`EnsureCreated`, cadena de conexión SQLite, `catch` genéricos). No es una auditoría completa: validar cada punto antes de ejecutarlo.

## Avance (2026-11-27): barrera y semáforo en el flujo de pesaje

### Hecho
- [x] **Automatización** (Configuración › Control › Automatización, apagada por defecto, por puesto): báscula libre → verde (o rojo, configurable); vehículo encima (desde el peso mínimo, 500 kg por defecto) → rojo; pesada de entrada o salida guardada → verde y barrera abierta (configurable por etapa); la barrera se cierra sola solo cuando la báscula lleva vacía la espera configurada (5 s).
- [x] **Fallo seguro**: si la báscula se desconecta o el equipo deja de responder, el semáforo pasa a rojo y la barrera no se abre ni se cierra sola; el pesaje se guarda igual y se avisa en Pesaje. Al cerrar la app: rojo, y barrera cerrada solo si la báscula está vacía. Una orden de semáforo que no llega se reintenta.
- [x] **Vigilante en el Arduino**: con el sketch nuevo, si la app deja de enviar el pulso de vida (8 s) el propio Arduino pone el semáforo en rojo. Lectura de órdenes por línea completa (antes una orden podía partirse).
- [x] **Modbus RTU y TCP desde la pantalla Control**: unidad, bobina de barrera (mantenida o pulso con bobina de cerrar), semáforo por bobinas (rojo/verde, nunca los dos a la vez) o por registro. Se reemplazaron `ModbusBarrierService`/`ModbusTrafficLightService`, que no leían la respuesta de las escrituras, por `ModbusAccessService` (una conexión compartida, cada orden espera respuesta). Migración `AddAccessDeviceOptions` en SQLite y PostgreSQL.
- [x] Conexión automática del equipo al abrir la app (solo con la automatización encendida) y semáforo del mismo equipo que la barrera (antes se tomaba el primero de la lista).
- [x] **Módulos opcionales** (cámara, barrera, semáforo): se eligen en el primer arranque y en Configuración › Puesto. Lo no instalado desaparece de Pesaje (incluida la columna derecha completa si queda vacía), de las pestañas de Configuración y de la pantalla Control; al activarlo vuelve a aparecer sin reiniciar. Una barrera o semáforo instalado pero desconectado ahora se muestra con el aviso "Equipo desconectado" en vez de ocultarse.
- [x] **Primer proyecto de pruebas** (`PesaControl.Tests`, 27 pruebas): flujo completo, fallas, Modbus contra un módulo TCP simulado y guardado en SQLite.

### Pendiente de este tramo
- [ ] Reflashear el Arduino con el sketch nuevo y probar en la estación: ciclo entrada/salida, cable desconectado y app cerrada a la fuerza (el semáforo debe quedar en rojo a los 8 s). El sketch no se compiló en esta tanda.
- [ ] Probar con un módulo Modbus real (p. ej. relés RTU/TCP) y ajustar direcciones por marca.
- [ ] Probar la interfaz a mano en Windows: en esta tanda solo se compiló.
- [ ] El Arduino se reinicia al abrir el puerto y su `setup()` baja la barrera: si se conecta con un camión debajo, la barrera baja. Evaluar no reiniciar (DTR) o no mover el servo en `setup()`.

## Avance reciente (2026-11-11, rama `feature/file-exchange`)

### Hecho
- [x] **ANPR eliminado**: servicio PlateRecognizer, `PlateRecord`, `PlateRecognitionResult`, la tabla y su paso por exportación/importación (los respaldos antiguos con patentes se importan ignorando ese dato). La app ya no necesita internet para operar.
- [x] **Migraciones aplastadas** en un único `InitialCreate` por proveedor, y las bases arrancan vacías. Desde la primera entrega quedan congeladas.
- [x] **Detección del equipo de acceso**: el sketch de Arduino responde `CAPS` (barrera/semáforo instalados) y la app solo muestra las salidas que existen (`IAccessDeviceInfo`). Con un sketch antiguo asume barrera y semáforo.
- [x] **Cámaras y Control dentro de Configuración**, visibles solo para el SuperAdmin; pestaña Control con cambios sin guardar controlados. En Pesaje se puede elegir mostrar u ocultar barrera, semáforo y cámara (preferencias por puesto).
- [x] **Cámara**: la vista previa ya no bloquea al llamarla y tolera cuadros dañados o el cierre de la app.
- [x] **Rediseño** de Usuarios, Control, Cámaras y la barra lateral de Pesaje.

### Pendiente de este tramo
- [ ] Confirmar el cambio de color de tarjetas y barra lateral (`SurfaceCard` y `SidebarBg` en `#C5D4EB`).
- [ ] Reflashear el Arduino con el sketch nuevo (comando `CAPS`) y probar con equipo real, incluido el caso de una sola salida instalada.
- [ ] Probar la app a mano: no hay pruebas automáticas y este tramo solo se verificó compilando.
- [ ] Revisar las advertencias de compilación (11), p. ej. el evento `DahuaDvrService.ErrorOccurred` sin usar.

## Avance (actualizado el 2026-10-20)

Todo lo hecho está en la rama `feature/postgresql` (aún sin fusionar a `dev`). Probado contra PostgreSQL 18 local: el login entra al panel.

### Hecho
- [x] **A1: migración a PostgreSQL** con migración inicial limpia (`InitialCreate`), `MigrateAsync` en lugar de `EnsureCreated`, y sin el SQL crudo de SQLite. `dotnet-ef` queda como herramienta local.
- [x] **Cadena de conexión** desde la variable de entorno `PESACONTROL_DB` o `dbsettings.json` (ignorado por git; plantilla en `dbsettings.example.json`).
- [x] **Importación de respaldos transaccional**: ya no borra un archivo `.db`; vacía las tablas dentro de una transacción y realinea las secuencias de IDs.
- [x] **Fechas**: guardadas como `timestamp without time zone` (hora local). Un convertidor pasa a local las fechas en UTC al guardar (`LocalDateTimeConverter`).
- [x] **Políticas de credenciales** (`PesaControl.core/Security`):
  - Contraseña: 14 a 128 caracteres para SuperAdmin y Admin; 8 a 128 para Operator y Viewer. Sin reglas de composición (criterio NIST).
  - Usuario: 3 a 50 caracteres ASCII (letras, números, punto, guion y guion bajo), sin espacios. El login distingue mayúsculas y minúsculas.
  - Nombre completo: espacios normalizados y máximo 100 caracteres.
- [x] **Pantalla "Crear usuario administrador"**: nombre y apellido (primer campo) y usuario obligatorios, contraseña con confirmación y ojito, errores bajo cada campo, campos obligatorios marcados con `*`.
- [x] **Gestión de usuarios**: aplica las políticas y pide confirmar la contraseña; los campos de contraseña se limpian al reabrir el editor.
- [x] **Arranque**: la base se inicializa en `App.OnStartup`; si no hay Admin se muestra solo "Crear usuario administrador" y luego el login, con un mensaje de confirmación.
- [x] **Login**: errores bajo cada campo y un único mensaje para credenciales incorrectas, Enter para ingresar, botones minimizar y cerrar, cierre con Esc y arrastre de la ventana.
- [x] **Bloqueo al entrar al panel corregido**: `DashboardWindow` esperaba consultas con `.GetAwaiter().GetResult()` en el hilo de la interfaz, lo que con PostgreSQL provoca un bloqueo mutuo. Ahora se carga con `DashboardWindow.CreateAsync`. El comando "Ver detalle" de registros tenía el mismo problema.
- [x] **Documentación**: `REQUISITOS_CLIENTE.md` y `AGENTS.md` actualizados.

### Aprendizajes y riesgos que quedaron
- **Esperas síncronas sobre código asíncrono**: con SQLite pasaban desapercibidas; con PostgreSQL congelan la interfaz. Quedan dos `.GetResult()` en `SensocarA12Protocol` y `SensocProtocol` (puerto serie al cerrar, no base de datos); revisar si hay otros al añadir módulos.
- **Fechas**: usar `DateTime.UtcNow` o `DateTime.Now` es indistinto para la base gracias al convertidor, pero conviene unificar el criterio al implementar la auditoría.
- **Faltan pruebas automáticas contra PostgreSQL**: tanto el error de las fechas como el del bloqueo habrían aparecido en una prueba de integración básica (crear usuario, iniciar sesión, abrir el panel).
- **Pendientes menores detectados**:
  - Al renombrar un usuario no se comprueba que el nuevo nombre no esté en uso por otro (la base lo impide, pero con un error técnico).
  - Hay `catch` vacíos en el flujo de arranque y de cámaras.
  - El login muestra "No se pudo conectar con la base de datos" para cualquier excepción; conviene registrar la causa real cuando exista el registro de errores.

## Decisiones tomadas

- **Multi-puesto desde el inicio**: varios puestos de pesaje comparten los mismos registros.
- **Motor de base de datos: PostgreSQL** (reemplaza a SQLite). Sin límite práctico de tamaño y sin costo de licencia.
- **Fotos de cámaras: archivos en una carpeta compartida del servidor**, no dentro de la base. La base guarda la ruta relativa.
- **El servidor puede ser un PC normal** del cliente (siempre encendido, IP fija). Ver [REQUISITOS_CLIENTE.md](REQUISITOS_CLIENTE.md).
- **Dos modos de instalación**: "servidor + puesto" y "solo puesto".
- **Fechas en hora local sin zona horaria**: todos los puestos de una instalación comparten zona horaria.
- **Usuario sensible a mayúsculas y minúsculas** en el login, a propósito.
- **Contraseñas**: se prioriza el largo sobre la complejidad; el mínimo es menor para Operator y Viewer, que las escriben con frecuencia en el puesto.
- **Cada puesto debe poder pesar con y sin conexión** (diseño local-first, ver la sección "Operación con y sin conexión"). Almacén local: **SQLite embebido**; servidor central: **PostgreSQL**.
- **Numeración de tickets por serie de puesto** (`A-2026-10-0001`, `B-2026-10-0001`): sin huecos dentro de cada puesto y sin depender de la red.
- **Camión que entra por un puesto y sale por otro sin conexión: se permite el registro manual** de la salida, con los datos del ticket impreso.
- **Sin límite de tiempo sin conexión**: un puesto puede trabajar indefinidamente sin servidor (incluso un cliente con un solo puesto sin red). Los registros se pueden **exportar a un archivo, llevarlos en un pendrive y cargarlos en otro equipo**.

## Decisiones pendientes

- **¿Guardar las fotos en un servidor en la nube?** Por ahora se usa la carpeta compartida local. Revisar más adelante como opción adicional. A considerar: dependencia de internet en los puestos, costo mensual de almacenamiento, seguridad del servicio expuesto y responsabilidad sobre los datos de todos los clientes.

## Operación con y sin conexión (local-first) — nuevo, es el cambio de arquitectura más grande

Cada puesto guarda y numera en un **almacén local** y sincroniza con el servidor cuando hay conexión. Sin servidor, el puesto sigue funcionando de forma autónoma y los datos viajan en archivos.

### Decisión tomada: almacén local SQLite y servidor central PostgreSQL (2026-10-21)
- Cada puesto usa **SQLite embebido** como almacén local (sin instalación ni administración) y funciona solo, sin servidor.
- **PostgreSQL es el servidor central**, usado cuando hay conexión para consolidar y compartir datos entre puestos.
- Implica mantener **dos proveedores de EF Core** (SQLite local y Npgsql central) y dos juegos de migraciones (`Migrations/Sqlite` y `Migrations/Postgres`), con las entidades compartidas.
- La migración a PostgreSQL ya hecha sigue siendo válida como lado servidor y como esquema. Lo que se rehace es qué base usa directamente cada puesto (hoy habla con PostgreSQL).
- Configuración y datos del puesto (código de puesto, báscula, cámaras, impresora, contador de tickets) viven **solo en el almacén local**, no en la base compartida.

### Diseño
- **Numeración:** cada puesto tiene un **código** (en su configuración) y una serie propia. El contador vive en el almacén local y se incrementa **en la misma transacción** que guarda el pesaje, por lo que no deja huecos. Anular un ticket (`Cancelled`) conserva su número; los pesajes nunca se borran.
- **Clave natural global:** el número con el código de puesto es único en todo el sistema, así que importar o sincronizar dos veces el mismo pesaje es **idempotente** (se omite o se fusiona, no se duplica).
- **Propiedad por campos:** los datos de entrada pertenecen al puesto que creó el ticket y los de salida al puesto que registró la salida. Al fusionar dos mitades del mismo ticket se toma cada grupo de campos de su dueño.
- **Salida en otro puesto sin conexión:** pantalla de **registro manual de salida** donde se escribe el número del ticket impreso, la placa y el peso de entrada. Al sincronizar, el servidor une las dos mitades por el número del ticket.
- **Login sin conexión:** copia local de los usuarios (con su hash Argon2id). Los cambios de usuarios y catálogos requieren conexión con el servidor.
- **Fotos:** se guardan siempre en local y se suben al sincronizar (o viajan dentro del archivo de intercambio).
- **Relojes:** guardar la hora del puesto y la de recepción en el servidor.

### Tareas
- [x] Código de puesto: 1 a 4 caracteres (letras y números, en mayúsculas), se pide en el primer arranque justo después de crear el Admin (también si una base existente no lo tiene) y el Admin puede cambiarlo en Configuración › Puesto. Vive solo en el almacén local y **no viaja en los respaldos**. *Hecho en la rama `feature/station-series`.*
- [x] (parte 1) Almacén local SQLite en cada puesto, con `LocalDbContext` y `CentralDbContext` sobre un modelo compartido y migraciones por proveedor. *Hecho en la rama `feature/local-store`.*
- [x] Contador local por serie de puesto, asignado en `CreateAsync` dentro de la misma transacción que guarda el pesaje (formato `STGO-2026-10-0001`, reinicio mensual). Probado: 100 pesajes concurrentes sin huecos y un guardado fallido no consume número. *Hecho.*
- [x] Agregar a los pesajes: fecha de modificación y estado de sincronización. `ModifiedAt`, `SyncStatus` (`Pending` o `Synced`) y `SyncedAt`; migración `AddWeighingSyncState` en SQLite y PostgreSQL (los pesajes existentes parten pendientes, con su última hora real). `LocalDbContext` los asigna en cada guardado (cualquier pantalla, servicio o importación deja el pesaje en `Pending`); la sincronización debe marcar `Synced` con `ExecuteUpdate`, condicionado a que `ModifiedAt` no haya cambiado, para no perder una edición hecha durante la subida. Probado: crear, sincronizar y volver a modificar. *Hecho en la rama `feature/file-exchange`.*
- [ ] Servicio de sincronización en segundo plano (subir pendientes, bajar catálogos y tickets abiertos), con reintentos.
- [ ] **Exportación incremental a archivo** (los pesajes que se elijan, con sus fotos) e **importación que fusiona sin borrar** (no reutilizar tal cual la restauración actual, que vacía las tablas).
  - *Tramo 1 hecho en la rama `feature/file-exchange`:* servicio `WeighingExchangeService` y archivo zip (`exchange.json` con los pesajes y los datos de su empresa y producto en lugar de los Id locales, `manifest.json` con la suma de verificación y `photos/`). Probado: exportación e importación de pesajes con sus fotos. *(Se probó antes con una marca de "pendiente de exportar", que se eliminó en el tramo 4.)*
  - *Decisiones:* los catálogos se emparejan por RUT (sin puntos ni guiones) y luego por nombre sin distinguir mayúsculas; sin cifrado por ahora; **sin fechas de modificación**: si el mismo ticket llega con datos distintos en el mismo grupo (entrada o salida), se conserva la versión local y se informa el conflicto en el resumen.
  - *Tramo 2 hecho:* importación que fusiona sin borrar (`WeighingExchangeService.ImportAsync`). Verifica la suma de verificación antes de tocar la base y es todo o nada; empareja empresas por RUT y luego por nombre, y productos por nombre; une la entrada y la salida de un mismo ticket; ante datos distintos conserva el local y lo informa; una anulación prevalece; importar dos veces no duplica; Probado con dos puestos simulados (STGO y RM), con archivo alterado, archivo ajeno, y reinstalación del propio puesto, cuyo contador de tickets continúa después del mayor número.
  - *Tramo 3 hecho (rediseñado):* el intercambio vive en la pantalla **Registros**, no en una pestaña aparte. Una casilla por pesaje, **Seleccionar todos** (todo el filtro, en todas las páginas) y **Quitar selección**, contador "N seleccionados de T", **Exportar seleccionados** e **Importar archivo** (para llevar solo lo nuevo basta filtrar por fechas y pulsar Seleccionar todos); tras importar se abre una ventana con el resumen y la lista de conflictos y la lista se refresca. Solo SuperAdmin, Admin y Operator ven estas acciones (Viewer no). Verificado con la vista real: selección entre páginas, filtros, exportar 24 de 25, importar, archivo inválido, rol Viewer y sin errores de enlace de datos. Probado a mano el 2026-11-04 con la app abierta: cuadros de Guardar y Abrir archivo de Windows y ventana de resultado (importar un archivo de otro puesto con 4 pesajes: 4 nuevos y, al repetirlo, 4 sin cambios; la empresa con el mismo RUT se reutilizó).
  - *Tramo 4 hecho (simplificación):* se eliminó la marca de "pendiente de exportar" (campo `ExportPending`, filtro y columna Exportación): para saber qué llevar se usan los filtros de fecha de Registros. Migración `RemoveExportPending` en SQLite y PostgreSQL. Si más adelante la sincronización con el servidor necesita saber qué falta por subir, tendrá su propio estado de sincronización (ver la tarea "versión o fecha de modificación y estado de sincronización").
- [ ] Registro manual de salida en otro puesto.
- [ ] Copia local de usuarios para el login sin conexión.
- [ ] Indicador visible del estado de conexión y de los registros pendientes de sincronizar.
- [ ] Revisar la pestaña "Red" de Configuración (modos Local, Servidor y Cliente con puerto y URL): es anterior a este diseño y probablemente se reemplace por la configuración de sincronización con el servidor central.
- [ ] Ampliar `ExportImportService` y su `ExportPackage` (hoy exporta todo y la importación reemplaza todo).

## Multi-puesto (nuevo, implica cambios en el código)

Estado actual: en cada entrada y salida se fotografía con la cámara individual (si está transmitiendo) y con los canales elegidos del DVR (si está conectado). Las fotos se guardan con ruta relativa bajo una carpeta raíz configurable en Configuración › Cámaras (vacía = `%LocalAppData%\PesaControl\Photos`); la variable `PESACONTROL_PHOTOS_PATH` sigue teniendo prioridad. `PhotoPath` y `PhotoPathExit` guardan la lista de fotos de cada etapa separada por `;` (sin cambio de esquema); las rutas absolutas antiguas se siguen leyendo. La carpeta raíz es de cada equipo: no viaja en el respaldo.

- [x] Cambiar `PhotoPath` y `PhotoPathExit` a rutas **relativas** (p. ej. `2026/10/T-1234-entry-cam.jpg`) con carpeta raíz configurable.
- [x] Organizar las fotos por año y mes.
- [x] Fotografiar también en la **entrada** (antes solo en la salida) y con los canales del DVR, no solo con la cámara individual.
- [ ] Si la red falla, guardar la foto en local y subirla después.
- [x] Quitar el `catch { }` vacío al guardar fotos: cada fuente que falla (sin respuesta en 5 s, error del DVR, carpeta sin permisos) se avisa en la barra de estado de Pesaje y se anota en el registro de errores (`%LocalAppData%\PesaControl\Logs`, botón "Ver registro de errores" en Configuración › Cámaras).
- [ ] Conectar la cámara y el DVR al abrir la app: hoy solo se fotografía si el administrador los conectó en Configuración › Cámaras durante la sesión.
- [ ] Separar la **configuración por puesto** (báscula, puerto serie, cámaras, impresora) de la configuración compartida.
- [x] Numeración de tickets sin duplicados entre puestos: resuelta con la serie por puesto (ver la sección local-first). *Antes, interino: contador atómico por mes (`TicketCounters`, `INSERT ... ON CONFLICT`); probado con 4 puestos simulados y 100 peticiones simultáneas. Si se pierde un número (p. ej. falla el guardado después de pedirlo) queda un hueco en la secuencia.*
- [ ] Control de concurrencia: dos puestos editando o cerrando el mismo ticket.
- [x] Qué hace un puesto sin conexión: **definido**, puede pesar con y sin conexión (ver la sección local-first).
- [ ] Registrar en la auditoría desde qué puesto se hizo cada acción.
- [ ] Respaldos en el servidor, de la base y de las fotos por separado.
- [ ] Política de retención de fotos.
- [ ] Pantalla de primer arranque con los modos "servidor + puesto" y "solo puesto" (dirección del servidor y carpeta de fotos).

## A. Cambios que pueden romper el proyecto actual

Hacer respaldo de la base de datos y trabajar en una rama de git antes de cada uno. Ordenados de mayor a menor riesgo.

### 1. Migrar a PostgreSQL con migraciones EF puras — **HECHO** (rama `feature/postgresql`, 2026-10-20)
- Archivos: `PesaControl.data/Data/DatabaseService.cs:25`, `PesaControl.data/Services/ExportImportService.cs:146`.
- Hoy: SQLite con `EnsureCreated`, una sola migración (`AddDvrSupport`) y ajustes manuales (`MigrateLegacyScaleConfigAsync`, SQL crudo tipo `ALTER TABLE ... TEXT`).
- No hay clientes con datos, así que **no hace falta detectar bases existentes ni insertar baseline a mano**. Basta con:
  - Cambiar el proveedor a Npgsql (PostgreSQL).
  - Borrar las migraciones actuales y generar una migración inicial limpia que incluya el esquema completo, absorbiendo `AddDvrSupport` y los ajustes manuales.
  - Reemplazar `EnsureCreated` por `Migrate()`.
  - Revisar SQL crudo y tipos específicos de SQLite (`TEXT`, `BLOB`).
- Revisar `ExportImportService` (importa/exporta con rutas de fotos y base local).
- Es el cambio más importante: sin migraciones no se pueden actualizar clientes con datos.
- Hacerlo en una rama de git; las bases SQLite de desarrollo se descartan.

### 2. Seguridad de la base de datos (reemplaza a SQLCipher)
- SQLCipher solo aplica a SQLite, por lo que se descarta.
- Usuario de base propio con contraseña fuerte (no `postgres`), generada por el instalador.
- Conexión solo desde la red local; no exponer el puerto a internet.
- Cadena de conexión protegida (DPAPI), no en texto plano.
- Conexión TLS si hay varios puestos en red.
- Respaldos cifrados o en ubicación con acceso restringido.

### 3. Sistema de licencias con HWID
- Riesgo: si el bloqueo falla (cambio de disco o placa), un cliente pagado queda fuera.
- Con multi-puesto hay que decidir si se licencia por puesto, por servidor o por número de puestos.
- Necesita:
  - Generador de claves aparte (herramienta propia, nunca incluida en el instalador).
  - Periodo de gracia.
  - Proceso de reactivación.
- Weight-Trak lo declara en su README, pero no tiene una implementación completa que copiar.

### 4. Reestructurar en capas (Domain / Application / Infrastructure)
- Riesgo alto: ~12.900 líneas, toca todo. No hacerlo antes de vender.
- Alternativa: aplicar solo inyección de dependencias y casos de uso nuevos para los flujos críticos (login, pesaje, cierre de ticket), dejando el resto como está.

### 5. Hash de contraseñas
- Mantener Argon2id (mejor que el BCrypt de Weight-Trak). **No cambiar.**

### 6. Esquema de roles y usuarios — **parcial**
- Hecho: políticas de contraseña, usuario y nombre por rol; creación del Admin dentro de la app; permiso `UserRoles.CanConfigureSystem` (la configuración del sistema es solo del SuperAdmin) y descripción del rol en el editor de usuarios. El SuperAdmin sigue creándose con `Provisioner`.
- Pendiente: protección del último SuperAdmin e inyección de dependencias.
- Riesgo medio: hay que migrar los usuarios existentes. `AuthService` se crea con `new AuthService()`.
- Hacerlo junto con la inyección de dependencias.

## B. Cambios seguros

### Imprescindibles para vender
- [ ] **Pruebas automáticas** (ya existe `PesaControl.Tests`, con el flujo de acceso; faltan el resto). Prioridad: `WeighingService`, protocolos de báscula (con tramas grabadas), `Argon2idPasswordHasher`, repositorios contra un PostgreSQL de prueba (no SQLite en memoria: se comporta distinto con fechas y concurrencia), `ExportImportService`. Incluir pruebas de integración de los flujos básicos (crear usuario, iniciar sesión, abrir el panel). Usar los fakes de Weight-Trak como modelo.
- [ ] **Auditoría**: registrar quién hizo qué (login, anulación o edición de pesajes, cambios de configuración y de usuarios).
- [ ] **Protección del último SuperAdmin**: no permitir eliminarlo ni degradarlo (`GuardaUltimoSuperAdmin` en Weight-Trak).
- [ ] **Pantalla de primer arranque** dentro de la app, que reemplace al proyecto `Provisioner`. *Avance: ya crea el Admin dentro de la app; falta el SuperAdmin y los modos servidor/puesto.*
- [ ] **Instalador** (MSIX, WiX o Inno Setup):
  - Datos en `%ProgramData%` o `%AppData%`, no junto al ejecutable.
  - Runtime incluido (self-contained).
  - Dependencias nativas de OpenCV y LibVLC empaquetadas.
- [ ] **Respaldos automáticos y verificados**: revisar `BackupViewModel`, probar la restauración y añadir rotación.
- [ ] **Registro de errores a archivo** (Serilog o similar). Hay ~28 `catch` que tragan errores, lo que impide dar soporte.

### Seguridad
- [ ] Bloqueo tras intentos fallidos de login, con aviso al operador de contactar a Administración.
- [ ] Confirmación de contraseña antes de acciones destructivas.

### Funcionalidad a tomar de Weight-Trak (según el mercado)
- [ ] Reglas de peso por eje y validación MOP (solo si se vende en Chile o para control vial).
- [ ] Maestros más completos: transportistas, clientes, lugares, vehículos (revisar qué cubre `CatalogsViewModel`).
- [ ] Flujos de recepción, despacho y servicio, con tipos de ticket.
- [ ] Reportes por folio y fechas; añadir exportación a Word (Excel y PDF ya existen).
- [ ] Control de contraseña reutilizable. *Avance: ya existe la confirmación con ojito en "Crear usuario administrador" y en usuarios, pero está duplicada en XAML; extraerla a un control compartido.*

### Opcional
- [x] **Módulo SAP de pago** (Business One y S/4HANA), con clave de activación por equipo y `PesaControl.LicenseTool` (2026-12-15). Ver `INTEGRACION_ERP.md`, sección 0. Falta probarlo contra un SAP real (ambiente de pruebas del primer cliente).
- [ ] **Otros ERP** (Softland, Defontana y demás): definidos en `INTEGRACION_ERP.md`. Se construyen cuando llegue un cliente: primero la carpeta de intercambio, después un conector por API sobre la misma cola.
- [ ] **Importación de catálogos desde Excel/CSV con plantilla**, para clientes que vienen de otro software de pesaje y quieren cargar sus maestros (transportistas, clientes, lugares, vehículos, productos).
  - Ofrecer una plantilla descargable por catálogo, con columnas fijas y ejemplos.
  - Validar antes de importar: columnas requeridas, duplicados, formatos (patentes, RUT u otros identificadores) y mostrar una vista previa con errores por fila.
  - Importación transaccional: o entra todo o no entra nada; opción de omitir o actualizar duplicados.
  - Registrar la importación en la auditoría.
  - Alcance: solo catálogos. No leer bases de otros programas ni importar historial de pesajes.
  - Reutilizar lo que ya exista en `ExportImportService` y las librerías de Excel/CSV del proyecto.

### Calidad
- [x] Se quitó el reconocimiento automático de patentes (ANPR), el código ambiguo asociado y la tabla `PlateRecords`. Como aún no hay entregas, no se añadió una migración `RemovePlateRecords`: las migraciones se aplastaron en una sola `InitialCreate` por proveedor (SQLite y PostgreSQL). Las bases creadas con las migraciones anteriores deben recrearse.
- [ ] Dejar `SerialTest` fuera del instalador y documentado.
- [ ] CI mínimo con `dotnet build` y `dotnet test`.
- [ ] README y manual de instalación y soporte.
- [x] **Verificación manual del aviso de cambios sin guardar** en Usuarios, Catálogos y Control (editor de dispositivos): comprobada en la app real el 2026-11-04. En Usuarios además se extendió al botón "Crear Usuario" y al lápiz de cada fila, que preguntan antes de reemplazar un editor con cambios.

## Orden de trabajo sugerido

1. ~~Migración a PostgreSQL y migración inicial limpia (A1).~~ Hecho.
2. **Siguiente:** operación con y sin conexión: (a) ~~código de puesto~~ y ~~almacén local con serie por puesto~~ (hechos), (b) resto de la configuración por puesto, (c) exportación e importación por archivo, (d) sincronización con el servidor, (e) registro manual de salida, (f) fotos compartidas y concurrencia.
3. Registro de errores, auditoría (con el puesto de origen) y protección del último SuperAdmin.
4. Primer arranque dentro de la app e instalador con los dos modos (servidor + puesto, solo puesto).
5. Pruebas sobre la lógica de pesaje (con PostgreSQL de prueba o contenedor, no SQLite en memoria).
6. Seguridad de la base (A2) y licencias (A3).
7. Inyección de dependencias gradual (A4/A6).
