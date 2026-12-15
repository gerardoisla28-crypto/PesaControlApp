namespace PesaControl.Core.Models;

public enum ErpEvent
{
    /// <summary>Pesaje completado: crear el documento en el ERP.</summary>
    Completed,
    /// <summary>Pesaje anulado después de enviarse: el ERP no se revierte solo, queda para revisión manual.</summary>
    Cancelled
}

public enum ErpExportStatus
{
    /// <summary>En cola, aún no se intenta o se reintentará.</summary>
    Pending,
    /// <summary>El ERP aceptó el documento.</summary>
    Sent,
    /// <summary>Falló; se reintenta solo hasta agotar los intentos.</summary>
    Failed,
    /// <summary>Necesita que una persona lo resuelva en el ERP (datos que faltan, anulación de un documento ya creado).</summary>
    NeedsReview,
    /// <summary>Descartado a mano desde Configuración › SAP.</summary>
    Discarded
}

/// <summary>
/// Cola de envíos de pesajes al ERP (tabla ErpExports del almacén local). Es independiente de
/// <see cref="WeighingRecord.SyncStatus"/>, que es la sincronización con el servidor central de PesaControl.
/// </summary>
public class ErpExport
{
    public int Id { get; set; }
    public int WeighingRecordId { get; set; }
    public WeighingRecord? WeighingRecord { get; set; }
    /// <summary>Destino, p. ej. "sap-b1" o "sap-s4".</summary>
    public string Target { get; set; } = "";
    public ErpEvent Event { get; set; }
    public ErpExportStatus Status { get; set; } = ErpExportStatus.Pending;
    public int Attempts { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime NextAttemptAt { get; set; } = DateTime.Now;
    public DateTime? SentAt { get; set; }
    public string? LastError { get; set; }
    /// <summary>Documento creado en el ERP, p. ej. "Entrada de mercancías 1234".</summary>
    public string? ExternalDocument { get; set; }
}
