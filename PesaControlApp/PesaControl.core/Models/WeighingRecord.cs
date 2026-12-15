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
    public DateTime WeighInTime { get; set; }
    public DateTime? WeighOutTime { get; set; }
    public decimal GrossWeight { get; set; }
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

    // Control de peso por eje (D.S. MOP 158): rodado elegido al pesar, máximo legal calculado entonces
    // y kilos sobre ese máximo (null si no se controló; 0 si estaba dentro de la norma).
    public string? MopCode { get; set; }
    public string? AxleGroups { get; set; }
    public decimal? LegalMaxKg { get; set; }
    public decimal? OverweightKg { get; set; }
    /// <summary>Máximo permitido de cada conjunto al pesar, p. ej. "RS:7000 2RD:18000 3RD:25000".</summary>
    public string? AxleGroupLimits { get; set; }

    /// <summary>Número de la guía de despacho del generador de carga (certificado MOP).</summary>
    public string? DispatchGuide { get; set; }

    /// <summary>Recepción o despacho (integración con ERP).</summary>
    public MovementType MovementType { get; set; } = MovementType.None;
    /// <summary>Documento del ERP contra el que se registra el peso: orden de compra en recepción, pedido o entrega en despacho.</summary>
    public string? ErpDocumentRef { get; set; }

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOverweight => OverweightKg > 0;

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public string MopText => LegalMaxKg is null ? ""
        : $"{MopCode} {AxleGroups}".Trim() + (IsOverweight ? $" · excede {MopCalculator.FormatKg(OverweightKg!.Value)}" : " · en norma");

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
    public string GrossWeightText => WeightFormat.Format(GrossWeight, WeightDecimals);

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public string TareWeightText => WeightFormat.Format(TareWeight, WeightDecimals);

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public string NetWeightText => WeightFormat.Format(NetWeight, WeightDecimals);

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public Product? Product { get; set; }
    public Company? Company { get; set; }
}
