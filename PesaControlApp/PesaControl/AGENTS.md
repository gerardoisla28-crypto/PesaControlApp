# PesaControl

App WPF de control industrial (.NET 10) para estaciones de pesaje de camiones: lectura de báscula, cámaras/DVR, barrera, semáforo y tickets. Solución de 5 proyectos en directorios hermanos, más un sketch Arduino.

## Estructura

```
PesaControl/              → PesaControl.UI (WPF WinExe, net10.0-windows) + PesaControl.slnx
PesaControl.core/         → PesaControl.Core (class lib, net10.0): modelos, protocolos, dispositivos, seguridad
PesaControl.data/         → PesaControl.Data (class lib, net10.0): EF Core: SQLite (almacén local del puesto) y PostgreSQL (servidor central), repositorios, exportación
PesaControl.Provisioner/  → consola para crear el SuperAdmin inicial (referencia Data)
PesaControl.LicenseTool/  → consola del fabricante: claves de activación de los módulos de pago (referencia Core; no se entrega)
SerialTest/               → consola de prueba del puerto serie
PesaControl.Tests/        → pruebas xUnit (net10.0) de Core y Data: flujo de barrera/semáforo, Modbus con un módulo TCP simulado, almacén SQLite
arduino/arduino_access_control/ → sketch .ino (barrera con servo + semáforo con 2 relés, ASCII a 9600 baud)
```

Cadena de dependencias: `UI → Core, Data → Core`; `Provisioner → Data`.

## Stack

- WPF + CommunityToolkit.Mvvm + MaterialDesignThemes
- Entity Framework Core: SQLite como almacén local de cada puesto y PostgreSQL (Npgsql) como servidor central (`DatabaseService`, `AppDbContext`, `LocalDbContext`, `CentralDbContext`)
- System.IO.Ports (serial RS232/RS485/USB), NModbus (Modbus RTU/TCP)
- LiveCharts2 (gráficos), QuestPDF (PDF), ClosedXML (Excel)
- Cámaras: LibVLCSharp / OpenCvSharp (RTSP/USB) y DVR Dahua (`DahuaDvrService`, `DahuaHttpClient`). Las cámaras USB/IP/RTSP (`CameraConfig`) se dan de alta en Configuración › Cámaras (⚙ Config en Cámara Individual); la tarjeta de cámara de Pesaje solo aparece si hay al menos una activa.
- Argon2id (Konscious) para hash de contraseñas (`Core/Security`)

El archivo de solución es `.slnx` (formato XML de VS2022+, no el `.sln` clásico). Debe compilarse desde `PesaControl/` o usando la ruta al `.slnx`.

## Módulos principales

- **Intercambio entre puestos**: `WeighingExchangeService` exporta los pesajes elegidos a un zip con `exchange.json`, `manifest.json` (suma de verificación) y fotos, e importa fusionando sin borrar (empareja empresas por RUT y luego por nombre; ante datos distintos conserva el local e informa el conflicto). Pantalla: Registros (casillas, filtros de siempre incluidas las fechas, exportar seleccionados e importar; solo SuperAdmin, Admin y Operator).
- **Tickets numerados por puesto**: `LocalWeighingDataService.CreateAsync` asigna `CÓDIGO-AAAA-MM-NNNN` en la misma transacción que guarda el pesaje; el código de puesto (`station_code`, 1 a 4 caracteres) se pide al primer arranque y no viaja en los respaldos.
- **Estado de sincronización**: cada `WeighingRecord` tiene `ModifiedAt`, `SyncStatus` (`Pending`/`Synced`) y `SyncedAt`. `LocalDbContext.SaveChanges` los fija en cada guardado; para marcar `Synced` usar `ExecuteUpdate` (no pasa por `SaveChanges`), con la condición `ModifiedAt == valor subido`.
- **Pesaje**: `ScaleManager`, `WeighingService` y protocolos `IWeighingProtocol` (Sensocar A12, Sensoc, Modbus RTU/TCP, serial, autodetección). Marcar entrada y salida solo registra peso estable y reciente (`ScaleInstance.HasFreshStableWeight`); si no lo está, `WeighingViewModel` espera hasta `stable_weight_timeout_s` segundos (SystemConfigs, por defecto 10, se edita en Configuración → Puesto) y si no se estabiliza no guarda nada y avisa en naranja. Además de la marca del visor, `WeighingService` exige que el peso no varíe más de `StabilityToleranceKg` durante `StabilitySeconds` (por báscula, SystemConfigs `scale_stability_{Id}` = "kg;s", por defecto 10 kg y 1 s). Configuración › Báscula tiene la **lectura en vivo**: peso interpretado y trama cruda (texto y hex) de los protocolos que implementan `IRawTrafficSource` (serial, Sensoc, A12, ASCII/Modbus configurables y simulador; los canales `ByteChannel` emiten `Traffic`). Mientras está abierta, las básculas conectadas sueltan el puerto. La pantalla de Pesaje no repite datos: el peso en vivo y el estado de la báscula van solo en el visor (la barra lateral los muestra en las demás pantallas), «1ª/2ª pesada» muestran solo pesos ya registrados, y la lista del día trae solo los terminados (los abiertos están en Camiones en planta).
- **Acceso**: `IBarrierService` / `ITrafficLightService`. Cada equipo (Configuración › Control) guarda una fila de barrera y una de semáforo con el mismo nombre y comparte una sola conexión: `ArduinoAccessService` (UI, serie) o `ModbusAccessService` (Core, RTU/TCP sobre `ModbusClient`; barrera por bobina mantenida o pulso, semáforo por bobinas o registro). Ambos implementan `IAccessDeviceHealth` (pulso de vida). El dibujo del semáforo (Pesaje y Configuración › Control) muestra `TrafficLightVM.CurrentColor`, la última orden que recibió el equipo, no la posición de la barrera; sin conexión se ve apagado.
- **Módulos adicionales**: cámara, barrera y semáforo se marcan como instalados o no por puesto (`InstalledModules`, claves `module_camera`, `module_barrier`, `module_traffic_light` en `SystemConfigs`). Se preguntan en el primer arranque (`ModulesWindow`) y se cambian en Configuración › Puesto; `ModulesViewModel` es único y lo comparten Pesaje, Configuración, Control y la automatización. Lo apagado se oculta sin dejar huecos: pestañas Cámaras/Control, tarjetas de `WeighingSidebarView` y la columna derecha entera (se colapsa sola si no tiene tarjetas visibles). Sin elección guardada se asume todo instalado.
- **Automatización del pesaje**: `AccessFlowController` (Core, sin temporizadores propios, probado en `PesaControl.Tests`) decide semáforo y barrera: libre → color de reposo, vehículo sobre la báscula → rojo, pesada guardada → verde y barrera abierta, barrera cerrada solo con la báscula vacía el tiempo configurado; si falla la báscula o el equipo → rojo y la barrera no se mueve sola. `AccessAutomationViewModel` (UI) lo alimenta cada 500 ms y desde `WeighingViewModel` tras guardar. La configuración es del puesto (`SystemConfigs`, clave `access_automation`, JSON) y viene apagada.
- **Control por eje (D.S. MOP 158)**: `MopSettings`/`MopCalculator` (Core) con grupos de eje (sigla, límite, tolerancia), peso total máximo y rodados de la clasificación MOP (código, nombre, conjuntos "RS 2RD 3RD"). Se guarda por puesto en `SystemConfigs` (`mop_settings`, `mop_group_N`, `mop_rodado_N`) y se edita en Configuración › Ejes y MOP; viene apagado. Con báscula de plataforma completa solo se compara el peso total con el máximo legal del rodado (el menor entre la suma de sus conjuntos y el total). El pesaje guarda `MopCode`, `AxleGroups`, `LegalMaxKg` y `OverweightKg` (migración `AddMopAxleCheck`); fuera de norma se guarda igual, se marca en Registros y el ticket lo declara junto con la nota del decreto. Los límites de fábrica son los de la Tabla I del decreto (manual de Vialidad 2018).
- **Pesaje por ejes, detenido**: `StaticAxleWeighing` (Core, probado sin interfaz) resta lecturas estables del peso total a medida que sube cada conjunto; sirve con cualquier visor en báscula de plataforma completa. `WeighingViewModel.Axles.cs` lo ofrece solo en la pesada con carga y con un rodado de límites completos. Es opcional; empezado, la pesada no se guarda si faltan conjuntos o si el total cambió más de 60 kg. Se guarda en `WeighingRecord.AxleGroupWeights` ("RS:6500 2RD:16900", migración `AddAxleGroupWeights`); `IsOverweight` y `MopCalculator.ExcessText` cuentan el total y cada conjunto (`OverweightKg` sigue siendo solo el total). Protocolo «Simulador por ejes» (`AxleSimulatorProtocol`) para probar sin báscula. La exactitud contra el D.S. 18/1993 no está medida.
- **Tickets**: `ITicketPrinter` con `EscPosPrinter` (texto crudo en PC850) y `WindowsPrinter`. `TicketPrintService` (UI) elige la impresora guardada en `SystemConfig` (`ticket_printer_name`, `ticket_printer_mode` = `escpos`/`windows`; pestaña Configuración > Tickets) y, si no hay impresora o falla, abre el cuadro de impresión de Windows. Nunca se imprime automáticamente: solo desde Registros (botón Imprimir ticket o el detalle del registro).
- **Módulo SAP (de pago)**: `SapModuleViewModel` (UI, único, lo comparten Pesaje, Catálogos y Configuración › SAP) comprueba la clave (`LicenseVerifier`, Core/Licensing: ECDSA P-256, atada a `MachineIdentity`, guardada en `license_sap`), lee `SapSettings` (claves `sap_*`) y cada minuto envía la cola `ErpExports` (`ErpOutboxService`) con `SapB1Connector` (Service Layer) o `SapS4Connector` (OData v2). Pesaje guarda `MovementType` y `ErpDocumentRef`; Catálogos, `ErpCode` de producto y empresa. Las claves se emiten con `PesaControl.LicenseTool` (no se entrega a clientes; la clave privada vive fuera del repositorio). Detalle en `INTEGRACION_ERP.md`.
- **Varios productos por pesaje**: sin clave de activación; lo habilita el SuperAdmin en Configuración › Varios productos (`MultiProductModuleViewModel`, `SystemConfigs` `module_multi_product_enabled` = "1", viene apagado). Habilitado, Pesaje muestra la casilla «Carga mixta»: los kilos de cada producto salvo el último se escriben (declarados, p. ej. de la guía) o se pesan por etapas con ⚖ después de la 1ª pesada (diferencia con la pesada anterior; `ScaleKg` en la línea, se guarda al tiro en el pesaje abierto); el último se lleva el resto del neto (`ProductLines.Distribute`, Core); si lo escrito llega al neto no se guarda la pesada. Las líneas van en `WeighingRecord.ProductLinesJson` (JSON `{"p":Id,"n":nombre,"kg":kilos}`, migración `AddProductLines`) y `ProductId` queda con el producto de la 1ª línea. Ticket, Registros (filtro por producto incluido), Excel/PDF, Reportes, intercambio entre puestos y SAP (una línea del documento por producto, `ErpLines`) usan el detalle. Apagado, la opción no aparece y cada pesaje lleva un producto.
- **Avisos de error**: todo lo que pasa por `AppLog` (Core) se publica en `AppLog.Logged`; los errores de equipos usan `AppLog.DeviceError(área, equipo, mensaje)` (báscula, barrera, semáforo, cámaras, DVR, automatización). `AlertCenter` (UI) los junta y la franja fija de `DashboardWindow` muestra el último con su hora y el primer paso a seguir; «Ver pasos» abre `AlertsWindow` con el historial y los pasos de `TroubleshootingGuide` (Core). Al reconectar un equipo se llama `AlertCenter.Instance.Resolve(área, equipo)`. Los errores no capturados de la interfaz también se registran y se muestran ahí en vez de cerrar la app.
- **Datos**: migraciones EF por proveedor en `Migrations/Sqlite` y `Migrations/Postgres` (`InitialCreate`), exportación/importación (`ExportImportService`), Excel y PDF.
- **Marca**: rama `PM7` = WeighTruck 3.0.0, desarrollado por PM7 Group. Nombre, empresa y versión visibles salen de `AppBrand` (Core) más `<Version>` en `PesaControl.UI.csproj`; `Assets/product-logo.png` es el original del diseño; de él sale, con `Assets/generar_icono.py`, `product-tile.png` (solo el emblema) y los tamaños de 16 a 48 px de `app.ico` (emblema sobre círculo blanco; desde 64 px son los originales). Tema claro obligatorio (se usa al sol/aire libre: nada de fondos oscuros, tampoco en el visor); índigo y turquesa solo como acentos (MaterialDesign Light, Indigo/Cyan; paleta en `Resources/Themes/Colors.xaml`) y logo de PM7 Group (`Assets/pm7-logo.png`) en login y barra lateral. Los nombres internos (espacios de nombres, carpeta `%LocalAppData%/PesaControl`, `.pesabackup`) no cambian.
- **Usuarios**: roles en `UserRoles` (SuperAdmin, Admin, Operator, Viewer); `AuthService` en UI.

## Comandos

```powershell
dotnet build ./PesaControl/PesaControl.slnx
dotnet run --project ./PesaControl/PesaControl.UI.csproj
dotnet run --project ./PesaControl.Provisioner   # crear SuperAdmin (pide ruta de la base local, usuario y contraseña)
dotnet test ./PesaControl.Tests                  # pruebas automáticas (no necesitan Windows ni hardware)
```

En Linux, la interfaz WPF compila con `-p:EnableWindowsTargeting=true` (no se puede ejecutar).

Sketch Arduino nuevo: `CAPS` responde `WDT=1`; `PING`/`PONG` y `WDT n` arman un vigilante que pone el semáforo en rojo si la app deja de comunicarse. La app sigue funcionando con el sketch antiguo (sin vigilante).

## Gotchas

- `AuthService` se instancia manualmente (`new AuthService()`). Migrar a inyección de dependencias en fases posteriores.
- Las contraseñas usan Argon2id (`Core/Security`), junto con las políticas de contraseña, usuario y nombre.
- `AppDbContext` es la base abstracta con el modelo compartido. La app solo usa `LocalDbContext` (SQLite, archivo en `%LocalAppData%/PesaControl/pesacontrol.db`, o la ruta de `PESACONTROL_DB_PATH`). `CentralDbContext` (PostgreSQL) es el lado servidor y aún no lo usa la app: se conectará con la sincronización (ver `PLAN_MEJORAS.md`).
- Antes de la primera entrega las migraciones se aplastaron en una sola `InitialCreate` por proveedor. Desde la primera entrega quedan congeladas: nunca se editan ni se borran, solo se agregan nuevas.
- Migraciones: `dotnet dotnet-ef migrations add Nombre --context LocalDbContext --project PesaControl.data --output-dir Migrations/Sqlite` (y `--context CentralDbContext --output-dir Migrations/Postgres` para PostgreSQL). Ambos contextos deben generar migraciones cuando cambie el modelo.
- Se quitó el reconocimiento automático de patentes (ANPR) y con él la tabla `PlateRecords` . Los respaldos antiguos que traigan patentes se importan igual: ese dato se ignora.
