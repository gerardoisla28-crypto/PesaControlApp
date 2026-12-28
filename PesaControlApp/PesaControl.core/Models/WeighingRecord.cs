namespace PesaControl.Core.Models;

public enum WeighingStatus
{
    WeighingIn,
    WeighingOut,
    Completed,
    Cancelled
}

/// <summary>Qué movimiento de inventario representa el pesaje en el ERP.</summary>
public enum MovementType
{
    /// <summary>No se indicó (pesajes anteriores o puestos sin integración).</summary>
    None,
    /// <summary>Recepción: entra material (compra a un proveedor).</summary>
    Receipt,
    /// <summary>Despacho: sale material (venta a un cliente).</summary>
    Dispatch
}

/// <summary>
/// Tipo de pesaje. Decide cuántas pesadas lleva, en cuál va cargado el camión y si se envía al ERP.
/// Los pesos se guardan por pasada: <see cref="WeighingRecord.GrossWeight"/> es la 1ª pesada y
/// <see cref="WeighingRecord.TareWeight"/> la 2ª; el bruto y la tara reales los dan <see cref="WeighingRecord.GrossKg"/>
/// y <see cref="WeighingRecord.TareKg"/> según el tipo.
/// </summary>
public enum WeighingType
{
    /// <summary>Recepción: entra cargado y sale vacío (1ª = bruto, 2ª = tara). Se envía al ERP como entrada.</summary>
    Reception = 0,
    /// <summary>Despacho: entra vacío y sale cargado (1ª = tara, 2ª = bruto). Se envía al ERP como salida.</summary>
    Dispatch = 1,
    /// <summary>Servicio a terceros: no mueve inventario. Una pesada, o dos si se pide tara.</summary>
    Service = 2,
    /// <summary>Prueba de la báscula: una pesada, no va al ERP ni a los reportes, el ticket dice PRUEBA.</summary>
    Test = 3
}

public static class WeighingTypes
{
    public static readonly WeighingType[] All = [WeighingType.Reception, WeighingType.Dispatch, WeighingType.Service, WeighingType.Test];

    public static string Label(WeighingType type) => type switch
    {
        WeighingType.Dispatch => "Despacho",
        WeighingType.Service => "Servicio",
        WeighingType.Test => "Prueba",
        _ => "Recepción"
    };

    /// <summary>Movimiento de inventario que representa en el ERP (None si no se envía).</summary>
    public static MovementType Movement(WeighingType type) => type switch
    {
        WeighingType.Reception => MovementType.Receipt,
        WeighingType.Dispatch => MovementType.Dispatch,
        _ => MovementType.None
    };

    /// <summary>Tipo de un pesaje guardado antes de existir el tipo: según su movimiento SAP, o recepción.</summary>
    public static WeighingType FromMovement(MovementType movement)
        => movement == MovementType.Dispatch ? WeighingType.Dispatch : WeighingType.Reception;

    /// <summary>¿El camión va cargado en la 2ª pesada? Solo en despacho (entra vacío, sale cargado).</summary>
    public static bool LoadedOnSecondPass(WeighingType type) => type == WeighingType.Dispatch;
}

public enum SyncStatus
{
    // Creado o modificado en este puesto y aún no confirmado por el servidor central.
    Pending,
    Synced
}

public class WeighingRecord : System.ComponentModel.INotifyPropertyChanged
{
    public int Id { get; set; }
    public string TicketNumber { get; set; } = "";
    public string StationCode { get; set; } = "";
    /// <summary>Recepción, despacho, servicio o prueba.</summary>
    public WeighingType WeighingType { get; set; } = WeighingType.Reception;
    /// <summary>Pesaje de una sola pesada (prueba, o servicio sin tara): se cierra al registrarla.</summary>
    public bool IsSinglePass { get; set; }
    public DateTime WeighInTime { get; set; }
    public DateTime? WeighOutTime { get; set; }
    /// <summary>Peso de la 1ª pesada (no siempre es el bruto: en despacho es la tara). Ver <see cref="GrossKg"/>.</summary>
    public decimal GrossWeight { get; set; }
    /// <summary>Peso de la 2ª pesada (no siempre es la tara: en despacho es el bruto). Ver <see cref="TareKg"/>.</summary>
    public decimal TareWeight { get; set; }
    public decimal NetWeight { get; set; }
    // Decimales del visor con el que se tomaron los pesos (0 si el visor no muestra decimales).
    public int WeightDecimals { get; set; }
    public string LicensePlate { get; set; } = "";
    public string PlateCountry { get; set; } = "CL";
    public string OperatorName { get; set; } = "";
    public string DriverName { get; set; } = "";
    public int? ProductId { get; set; }
    public int? CompanyId { get; set; }
    public WeighingStatus Status { get; set; } = WeighingStatus.WeighingIn;
    public string? PhotoPath { get; set; }
    public string? PhotoPathExit { get; set; }
    public string? EntryScaleName { get; set; }
    public string? ExitScaleName { get; set; }
    public bool IsExitWeightManual { get; set; }
    public string Notes { get; set; } = "";

    // Anulación: por qué, quién y cuándo. Null en los pesajes vigentes y en los anulados antes de pedir motivo.
    public string? CancelReason { get; set; }
    public string? CancelledBy { get; set; }
    public DateTime? CancelledAt { get; set; }

    /// <summary>Renglón de la anulación para el detalle y el ticket; vacío si el pesaje está vigente.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public string CancellationText => Status != WeighingStatus.Cancelled ? ""
        : (string.IsNullOrWhiteSpace(CancelReason) ? "Sin motivo registrado" : CancelReason)
          + (string.IsNullOrWhiteSpace(CancelledBy) ? "" : $" · {CancelledBy}")
          + (CancelledAt is { } at ? $" · {at:dd/MM/yyyy HH:mm}" : "");

    // Control de peso por eje (D.S. MOP 158): rodado elegido al pesar, máximo legal calculado entonces
    // y kilos sobre ese máximo (null si no se controló; 0 si estaba dentro de la norma).
    public string? MopCode { get; set; }
    public string? AxleGroups { get; set; }
    public decimal? LegalMaxKg { get; set; }
    public decimal? OverweightKg { get; set; }
    /// <summary>Máximo permitido de cada conjunto al pesar, p. ej. "RS:7000 2RD:18000 3RD:25000".</summary>
    public string? AxleGroupLimits { get; set; }
    /// <summary>Peso medido de cada conjunto, p. ej. "RS:6500 2RD:16900 3RD:20600"; null si solo se midió el total.</summary>
    public string? AxleGroupWeights { get; set; }

    /// <summary>Peso medido de cada conjunto con su máximo (vacía si no se midió por ejes).</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<AxleGroupCheck> AxleGroupChecks => MopCalculator.CheckGroups(AxleGroupWeights, AxleGroupLimits);

    /// <summary>Número de la guía de despacho del generador de carga (certificado MOP).</summary>
    public string? DispatchGuide { get; set; }

    /// <summary>Recepción o despacho (integración con ERP).</summary>
    public MovementType MovementType { get; set; } = MovementType.None;
    /// <summary>Documento del ERP contra el que se registra el peso: orden de compra en recepción, pedido o entrega en despacho.</summary>
    public string? ErpDocumentRef { get; set; }

    /// <summary>
    /// Carga mixta (módulo «Varios productos por pesaje»): las líneas en JSON, ver <see cref="ProductLines"/>.
    /// Null en un pesaje de un solo producto. <see cref="ProductId"/> guarda el producto de la 1ª línea.
    /// </summary>
    public string? ProductLinesJson { get; set; }

    /// <summary>Líneas de la carga mixta (vacía si el pesaje tiene un solo producto).</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<WeighingProductLine> ProductLineItems => ProductLines.Parse(ProductLinesJson);

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasProductLines => !string.IsNullOrEmpty(ProductLinesJson);

    /// <summary>Producto para listas, ticket y exportaciones: el nombre, o el detalle de la carga mixta.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public string ProductText => HasProductLines ? ProductLines.Summary(ProductLineItems, WeightDecimals) : Product?.Name ?? "";

    /// <summary>
    /// Productos de las líneas de la carga mixta por Id, con su código ERP. No se guarda: lo llena la cola
    /// de envío al ERP antes de enviar.
    /// </summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public Dictionary<int, Product>? LineProducts { get; set; }

    /// <summary>
    /// Kilos por producto: las líneas de la carga mixta, o el neto completo para el producto único.
    /// Lo usan los reportes para sumar por producto.
    /// </summary>
    public IEnumerable<(int? ProductId, string ProductName, decimal Kg)> ProductBreakdown()
    {
        if (HasProductLines)
            return ProductLineItems.Select(l => (l.ProductId, l.ProductName, l.Kg));
        return Product is null && ProductId is null ? [] : [(ProductId, Product?.Name ?? "", NetWeight)];
    }

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOverweight => OverweightKg > 0 || AxleGroupChecks.Any(g => g.ExcessKg > 0);

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public string MopText => LegalMaxKg is null ? ""
        : $"{MopCode} {AxleGroups}".Trim() + (IsOverweight ? $" · excede {MopCalculator.ExcessText(this)}" : " · en norma");

    // Última modificación en este puesto (hora local). La asigna el almacén local en cada guardado.
    public DateTime ModifiedAt { get; set; } = DateTime.Now;
    public SyncStatus SyncStatus { get; set; } = SyncStatus.Pending;
    // Cuándo el servidor central confirmó este pesaje; nulo mientras esté pendiente.
    public DateTime? SyncedAt { get; set; }

    // Estado de la pantalla de Registros (casilla de exportación): no se guarda ni viaja en los respaldos.
    private bool _isSelectedForExport;

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSelectedForExport
    {
        get => _isSelectedForExport;
        set
        {
            if (_isSelectedForExport == value) return;
            _isSelectedForExport = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelectedForExport)));
        }
    }

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasSecondPass => !IsSinglePass && (WeighOutTime is not null || Status == WeighingStatus.Completed);

    /// <summary>Bruto real (camión cargado), o null si esa pasada aún no se pesó.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public decimal? GrossKg => IsSinglePass ? GrossWeight
        : HasSecondPass ? Math.Max(GrossWeight, TareWeight)
        : WeighingTypes.LoadedOnSecondPass(WeighingType) ? null : GrossWeight;

    /// <summary>Tara real (camión vacío), o null si no hay (pesada única o pasada pendiente).</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public decimal? TareKg => IsSinglePass ? null
        : HasSecondPass ? Math.Min(GrossWeight, TareWeight)
        : WeighingTypes.LoadedOnSecondPass(WeighingType) ? GrossWeight : null;

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public string WeighingTypeText => WeighingTypes.Label(WeighingType) + (IsSinglePass && WeighingType == WeighingType.Service ? " (pesada única)" : "");

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public string GrossWeightText => GrossKg is { } kg ? WeightFormat.Format(kg, WeightDecimals) : "—";

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public string TareWeightText => TareKg is { } kg ? WeightFormat.Format(kg, WeightDecimals) : "—";

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public string NetWeightText => WeightFormat.Format(NetWeight, WeightDecimals);

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public Product? Product { get; set; }
    public Company? Company { get; set; }
}
