# Integración con ERP

PesaControl **sí puede integrarse con cualquier ERP**. La forma estándar en la industria del pesaje es que la romana no hable directo con el ERP: el software de pesaje guarda el pesaje con su ticket y después lo entrega al ERP, que registra la recepción (compra) o el despacho (venta) contra su propio documento.

Este documento deja definido **cómo** se hará, para no improvisar cuando llegue el primer cliente con ERP. Hoy (2026-12-15) no hay ningún cliente con ERP y no hay código de integración; lo que existe y lo que falta está en la sección 2.

Investigación de mercado y fuentes: documento "ERPs para integrar PesaControl" (2026-12-15).

---

## 1. Qué ERP se esperan (Chile)

| Prioridad | ERP | Vía prevista |
|---|---|---|
| Alta | Softland ERP | Carpeta de intercambio (importador de Softland); después Softland API |
| Alta | Defontana | Carpeta de intercambio; API a solicitar a Defontana |
| Alta | SAP Business One | Service Layer (REST/JSON) |
| Media | SAP S/4HANA / ECC (mineras, forestales, puertos) | Carpeta o API de PesaControl; el equipo SAP del cliente arma OData, RFC/BAPI o PI/PO |
| Media | Manager+, Random ERP | Carpeta de intercambio |
| Baja | Laudus, Nubox, Bsale | Carpeta de intercambio |
| Baja | Microsoft Dynamics 365 Business Central | API REST de Business Central |
| Baja | Odoo | JSON-RPC / XML-RPC |

La prioridad es una estimación por el tamaño de empresa que suele tener una romana camionera, no un dato de participación de mercado.

## 2. Estrategia en tres niveles

Se avanza de nivel solo cuando un cliente lo necesita. Cada nivel reutiliza el anterior.

1. **Nivel 0, manual (ya existe).** Registros › exportar a Excel (`ExcelExportService`). El cliente importa la planilla en su ERP. Sirve para empezar a vender sin desarrollo.
2. **Nivel 1, carpeta de intercambio (a construir, es la base universal).** Cada pesaje completado o anulado se escribe solo como archivo en una carpeta configurable. El ERP, o el integrador del cliente, lo toma desde ahí. Funciona con todos los ERP de la tabla.
3. **Nivel 2, conector directo por API (por cliente).** Un conector que toma los mismos datos del nivel 1 y los envía a la API del ERP. Se hace solo para el ERP del cliente que lo pague o lo pida.

### Lo que ya existe en el código y se reutiliza

| Pieza | Dónde | Uso para el ERP |
|---|---|---|
| Exportación a Excel | `PesaControl.data/Services/ExcelExportService.cs` | Nivel 0 |
| Paquete de intercambio entre puestos (`exchange.json` + `manifest.json` con SHA-256) | `WeighingExchangeService`, `PesaControl.core/Models/ExchangePackage.cs` | Modelo para el JSON del nivel 1: ya referencia empresa por RUT y producto por nombre, no por Id local |
| Normalización de RUT | `ExchangeKeys.NormalizeRut` | Cruce de proveedor/cliente con el ERP |
| Guía de despacho (`DispatchGuide`) | `WeighingRecord` | Documento de enlace en despachos |
| Datos MOP (`MopCode`, `LegalMaxKg`, `OverweightKg`, `AxleGroupLimits`) | `WeighingRecord` | Algunos ERP de transporte los piden |
| Protección de secretos con DPAPI | `PesaControl.data/Security/SecretProtector.cs` | Guardar usuario/clave/token del ERP en nivel 2 |
| Punto donde se cierra un pesaje | `WeighingViewModel` (asigna `WeighingStatus.Completed` y llama a `UpdateAsync`) | Disparador del nivel 1 |

**Ojo:** `SyncStatus` / `SyncedAt` de `WeighingRecord` son del **servidor central** de PesaControl, no del ERP. La integración con ERP necesita su propio estado (sección 4).

### Lo que falta (a construir cuando corresponda)

| Falta | Por qué |
|---|---|
| Tipo de movimiento: recepción o despacho | El ERP crea documentos distintos para cada uno. Hoy el neto es `|bruto − tara|` y no se guarda la dirección |
| Referencia del documento del ERP: orden de compra, pedido de venta o número de entrega | Sin ella el ERP no sabe contra qué documento registrar el peso |
| Código ERP de producto (`Product.ErpCode`) y de empresa (`Company.ErpCode`) | Los nombres no siempre coinciden con el maestro del ERP; el RUT ayuda para empresas, pero no para productos |
| Unidad de medida destino (kg o t) | Cada ERP tiene la suya |
| Estado de envío al ERP por pesaje | Saber qué se envió, qué falló y reintentar |
| Servicio de exportación automática y pantalla Configuración › ERP | Nivel 1 |

## 3. Contrato del archivo (nivel 1)

Es la "interfaz pública" de PesaControl hacia cualquier ERP. Se versiona: un cambio que rompa columnas sube `schemaVersion`.

### Carpeta y nombres

```
<carpeta configurada>\
  pendientes\   PesaControl escribe aquí
  procesados\   el ERP o el integrador mueve aquí lo que importó
  errores\      el ERP o el integrador mueve aquí lo que rechazó (+ un .txt con el motivo)
```

- Un archivo por evento: `<StationCode>_<TicketNumber>_<yyyyMMddHHmmss>.<json|csv>`.
- Escritura atómica: se escribe `*.tmp` y se renombra al terminar, para que el ERP nunca lea un archivo a medias.
- Formato elegible en la configuración: JSON (recomendado), CSV o ambos.
- La carpeta puede ser local o de red (UNC). Si no está disponible, el evento queda pendiente y se reintenta; nunca se bloquea el pesaje.

### Clave e idempotencia

- La clave única del pesaje es `stationCode + ticketNumber`. El ERP debe usarla para no duplicar.
- Si un pesaje se corrige, se emite un nuevo archivo con `event = "updated"` y la misma clave.
- Si se anula, `event = "cancelled"`. El ERP decide si revierte su documento.

### JSON (`kind = "erp-weighing"`, `schemaVersion = 1`)

```json
{
  "kind": "erp-weighing",
  "schemaVersion": 1,
  "event": "completed",
  "exportedAt": "2026-12-15T11:58:00-03:00",
  "appVersion": "1.0.0",
  "stationCode": "P01",
  "ticketNumber": "000123",
  "movementType": "receipt",
  "erpDocumentRef": "OC-4500012345",
  "dispatchGuide": "98765",
  "company": { "rut": "76.123.456-7", "name": "Áridos del Sur SpA", "erpCode": "PROV-0042" },
  "product": { "name": "Ripio 3/4", "erpCode": "MAT-RIP34" },
  "vehicle": { "licensePlate": "ABCD12", "plateCountry": "CL", "driverName": "Juan Pérez" },
  "weighIn":  { "time": "2026-12-15T10:02:11-03:00", "kg": 38450, "scale": "Romana 1" },
  "weighOut": { "time": "2026-12-15T10:41:37-03:00", "kg": 14210, "scale": "Romana 1", "manual": false },
  "grossKg": 38450,
  "tareKg": 14210,
  "netKg": 24240,
  "mop": { "code": "3RD", "legalMaxKg": 45000, "overweightKg": 0 },
  "operator": "operador1",
  "notes": ""
}
```

- Pesos siempre en **kg** con punto decimal; la conversión a toneladas la hace el ERP o el conector.
- Fechas en ISO 8601 con zona horaria.
- `movementType`: `receipt` (recepción, compra) | `dispatch` (despacho, venta) | `internal` (traslado o servicio de pesaje).
- Campos vacíos van como `null`, no se omiten.

### CSV (para ERP que solo importan planillas)

Separador `;`, UTF-8 con BOM (Excel en español lo abre bien), punto decimal, una fila por archivo, encabezado fijo:

```
schemaVersion;event;stationCode;ticketNumber;movementType;erpDocumentRef;dispatchGuide;companyRut;companyName;companyErpCode;productName;productErpCode;licensePlate;driverName;weighInTime;weighOutTime;grossKg;tareKg;netKg;mopCode;legalMaxKg;overweightKg;operator;notes
```

Si un ERP exige otro orden o nombres de columna, se resuelve con una **plantilla de columnas** en la configuración, no con código.

## 4. Diseño previsto en el código

Para que el día que se construya encaje con lo que hay:

- `PesaControl.core/Models/ErpSettings.cs`: modo (Desactivado / Carpeta / Conector), carpeta, formato, tipo de conector, URL, usuario, secreto protegido con `SecretProtector`, unidad.
- `PesaControl.core/Models/ErpExport.cs` (tabla `ErpExports`, en el almacén local): `WeighingRecordId`, `Event`, `Status` (Pending / Sent / Failed / Acknowledged), `Attempts`, `LastError`, `ExternalDocumentId`, `CreatedAt`, `SentAt`. Separada de `SyncStatus`.
- `PesaControl.data/Services/Erp/IErpConnector.cs`:
  ```csharp
  public interface IErpConnector
  {
      string Name { get; }
      Task<ErpSendResult> SendAsync(ErpWeighingDto weighing, CancellationToken ct);
      Task<ErpTestResult> TestConnectionAsync(CancellationToken ct);
  }
  ```
  Implementaciones: `FolderErpConnector` (nivel 1) y, por cliente, `SapB1ServiceLayerConnector`, `SoftlandApiConnector`, etc.
- `ErpOutboxService`: al completar, corregir o anular un pesaje encola un `ErpExport`; un temporizador en segundo plano envía los pendientes con reintentos y espera creciente. Nunca en el hilo de la interfaz y nunca bloqueando el pesaje.
- Configuración › ERP: elegir modo, probar conexión, ver la cola (pendientes, fallidos) y reenviar.
- Errores visibles en la franja de alertas de la app y en el registro.
- Migraciones en SQLite y PostgreSQL, como el resto del modelo.

## 5. Qué hacer cuando llegue un cliente con ERP

1. **Preguntar** (lista para la reunión con el cliente):
   - ¿Qué ERP y qué versión? ¿En la nube o instalado en sus servidores?
   - ¿Qué debe crear el pesaje en el ERP: recepción de compra, despacho/entrega de venta, solo un registro informativo?
   - ¿Contra qué documento: orden de compra, pedido, guía? ¿Quién digita ese número en la romana, o el ERP debe enviar la lista de camiones esperados?
   - ¿Cómo identifican productos y proveedores/clientes en el ERP (códigos)?
   - ¿Unidad: kg o toneladas? ¿Tolerancia entre el peso y la cantidad del documento?
   - ¿Tienen integrador o área de TI que pueda tomar archivos de una carpeta?
   - ¿Qué pasa si se anula o corrige un pesaje ya enviado?
2. **Si el cliente tiene integrador o el ERP importa archivos:** activar el nivel 1, entregar la sección 3 de este documento como especificación y acordar la carpeta. No hace falta desarrollo específico.
3. **Si quieren conexión directa:** pedir al proveedor del ERP la documentación de la API y un ambiente de pruebas (sandbox) con credenciales. Construir el conector siguiendo la sección 4 y probar con pesajes del simulador (`run-demo.ps1`) antes de producción.
4. **Mapear códigos:** completar `ErpCode` en Catálogos para productos y empresas (o importarlos desde el maestro del ERP).
5. **Puesta en marcha:** primera semana en paralelo (archivo + revisión manual en el ERP) antes de dejarlo automático.

## 6. Notas por ERP

### SAP Business One
- API: **Service Layer** (REST/JSON, sesión con `POST /b1s/v1/Login`).
- Recepción: `PurchaseDeliveryNotes` (Entrada de mercancías, pedido de compra como base con `BaseType = 22`, `BaseEntry`, `BaseLine`).
- Despacho: `DeliveryNotes` (Entrega, pedido de venta como base con `BaseType = 17`).
- Proveedor/cliente: `CardCode`; producto: `ItemCode`; el neto va en `Quantity` según la unidad del artículo.
- Alternativa sin API: campos de usuario (UDF) + importación con DTW (Data Transfer Workbench) desde el CSV.

### SAP S/4HANA / ECC
- Lo integra normalmente el equipo SAP del cliente: OData (S/4), RFC/BAPI (ECC, p. ej. entrada de mercancía con `BAPI_GOODSMVT_CREATE`) o su middleware (PI/PO, Integration Suite).
- PesaControl entrega la carpeta del nivel 1 o, si lo piden, expone los pesajes; ellos los consumen.

### Softland ERP
- Primero carpeta + importador de Softland (inventario/compras).
- Softland publica un módulo **Softland API** (clave API por usuario dedicado) que integra comprobantes, stock, compras, facturación y maestros. Confirmar con Softland Chile disponibilidad y versión para el cliente.

### Defontana
- ERP en la nube. No hay documentación pública de su API: pedirla a Defontana junto con credenciales de prueba. Mientras tanto, planilla de importación.

### Manager+, Random, Laudus, Nubox, Bsale
- Carpeta (CSV) con plantilla de columnas del importador de cada uno. Consultar si existe API al momento.

### Microsoft Dynamics 365 Business Central
- API REST (OData v4) con autenticación Microsoft Entra ID; recepción en pedidos de compra, envío en pedidos de venta.

### Odoo
- JSON-RPC / XML-RPC con usuario y clave API; recepción y entrega en `stock.picking`.

## 7. Fuera de alcance por ahora

- Recibir desde el ERP la lista de camiones o pedidos esperados (integración bidireccional). Se evalúa si un cliente lo pide; el diseño de la sección 4 lo admite agregando un método al conector.
- Leer o escribir directamente en la base de datos del ERP: no se hace, por soporte y garantía del proveedor del ERP.
