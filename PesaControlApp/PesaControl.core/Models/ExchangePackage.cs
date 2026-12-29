namespace PesaControl.Core.Models;

// Archivo de intercambio de pesajes entre puestos (pendrive). Los pesajes no llevan los Id locales de producto
// y empresa, que cambian de un equipo a otro: llevan sus datos y se reasignan al importar.
public class ExchangePackage
{
    public const string PackageKind = "weighing-exchange";
    public const int CurrentSchemaVersion = 1;

    public string Kind { get; set; } = PackageKind;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string StationCode { get; set; } = "";
    public string AppVersion { get; set; } = AppBrand.Version;
    public DateTime ExportedAt { get; set; } = DateTime.Now;

    public List<ExchangeCompany> Companies { get; set; } = [];
    public List<ExchangeProduct> Products { get; set; } = [];
    public List<ExchangeWeighing> Weighings { get; set; } = [];
}

public class ExchangeManifest
{
    public string Kind { get; set; } = ExchangePackage.PackageKind;
    public int SchemaVersion { get; set; } = ExchangePackage.CurrentSchemaVersion;
    public string StationCode { get; set; } = "";
    public DateTime ExportedAt { get; set; }
    public int WeighingCount { get; set; }
    public string Sha256 { get; set; } = "";
}

public class ExchangeCompany
{
    public string Name { get; set; } = "";
    public string RUT { get; set; } = "";
    public string Address { get; set; } = "";
    public string Phone { get; set; } = "";
}

public class ExchangeProduct
{
    public string Name { get; set; } = "";
}

public class ExchangeWeighing
{
    public string TicketNumber { get; set; } = "";
    public string StationCode { get; set; } = "";
    public WeighingStatus Status { get; set; }
    // Null en paquetes de versiones sin tipo de pesaje: se deduce del movimiento SAP.
    public WeighingType? WeighingType { get; set; }
    public bool IsSinglePass { get; set; }

    // Entrada
    public DateTime WeighInTime { get; set; }
    public decimal GrossWeight { get; set; }
    public int WeightDecimals { get; set; }
    public string? EntryScaleName { get; set; }
    // Primera foto, para los puestos con una versión anterior que solo leen una.
    public string? PhotoFile { get; set; }
    // Todas las fotos de la etapa (cámara y canales del DVR), por nombre de archivo dentro de photos/.
    public List<string>? PhotoFiles { get; set; }

    // Salida
    public DateTime? WeighOutTime { get; set; }
    public decimal TareWeight { get; set; }
    public decimal NetWeight { get; set; }
    public string? ExitScaleName { get; set; }
    public bool IsExitWeightManual { get; set; }
    public string? PhotoFileExit { get; set; }
    public List<string>? PhotoFilesExit { get; set; }

    // Datos del ticket
    public string LicensePlate { get; set; } = "";
    public string PlateCountry { get; set; } = "CL";
    public string OperatorName { get; set; } = "";
    public string DriverName { get; set; } = "";
    public string Notes { get; set; } = "";

    // Anulación; ausente en pesajes vigentes y en paquetes de versiones anteriores.
    public string? CancelReason { get; set; }
    public string? CancelledBy { get; set; }
    public DateTime? CancelledAt { get; set; }

    // Control por eje (D.S. MOP 158); ausente en paquetes de versiones anteriores.
    public string? MopCode { get; set; }
    public string? AxleGroups { get; set; }
    public decimal? LegalMaxKg { get; set; }
    public decimal? OverweightKg { get; set; }
    public string? AxleGroupLimits { get; set; }
    public string? AxleGroupWeights { get; set; }
    public string? DispatchGuide { get; set; }
    // Integración con ERP; ausente (None / null) en paquetes de versiones anteriores.
    public MovementType MovementType { get; set; }
    public string? ErpDocumentRef { get; set; }

    // Carga mixta (módulo «Varios productos por pesaje»): productos por nombre con sus kilos; null si hay uno solo.
    public List<ExchangeProductLine>? ProductLines { get; set; }

    // Referencias por datos, no por Id
    public string? ProductName { get; set; }
    public string? CompanyRut { get; set; }
    public string? CompanyName { get; set; }
}

public class ExchangeProductLine
{
    public string ProductName { get; set; } = "";
    public decimal Kg { get; set; }
}

public class ExchangeExportResult
{
    public string FilePath { get; set; } = "";
    public int Weighings { get; set; }
    public int Photos { get; set; }
}

public static class ExchangeKeys
{
    // "76.123.456-7" y "76123456-7" son la misma empresa: se compara sin puntos, guiones ni mayúsculas.
    public static string NormalizeRut(string? rut)
        => new string((rut ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    public static string NormalizeName(string? name)
        => string.Join(' ', (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}

public class ExchangeConflict
{
    public string TicketNumber { get; set; } = "";
    public string Field { get; set; } = "";
    public string LocalValue { get; set; } = "";
    public string IncomingValue { get; set; } = "";
}

public class ExchangeImportResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string SourceStationCode { get; set; } = "";
    public DateTime ExportedAt { get; set; }
    public int Inserted { get; set; }
    public int Updated { get; set; }
    public int Unchanged { get; set; }
    public int CompaniesCreated { get; set; }
    public int ProductsCreated { get; set; }
    public int PhotosCopied { get; set; }
    public List<ExchangeConflict> Conflicts { get; set; } = [];
}
