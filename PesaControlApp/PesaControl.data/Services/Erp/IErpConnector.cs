using PesaControl.Core.Models;

namespace PesaControl.Data.Services.Erp;

public enum ErpSendOutcome
{
    /// <summary>El ERP creó el documento (o ya existía uno para este ticket).</summary>
    Sent,
    /// <summary>Falla pasajera (red, servidor caído, sesión): se reintenta solo.</summary>
    RetryLater,
    /// <summary>El ERP rechazó los datos (orden cerrada, código inexistente…): reintentar igual no sirve.</summary>
    NeedsReview
}

public sealed record ErpSendResult(ErpSendOutcome Outcome, string? Document = null, string? Error = null)
{
    public static ErpSendResult Ok(string document) => new(ErpSendOutcome.Sent, document);
    public static ErpSendResult Retry(string error) => new(ErpSendOutcome.RetryLater, null, error);
    public static ErpSendResult Review(string error) => new(ErpSendOutcome.NeedsReview, null, error);
}

/// <summary>
/// Envía un pesaje completado a un ERP. Cada implementación crea el documento que corresponde
/// (entrada de mercancía en recepción, entrega o salida de mercancía en despacho) y debe ser idempotente:
/// si ya existe un documento con el número de ticket, lo informa como enviado en vez de duplicarlo.
/// </summary>
public interface IErpConnector : IAsyncDisposable
{
    /// <summary>Destino que se anota en la cola, p. ej. "sap-b1".</summary>
    string Target { get; }

    /// <param name="record">Pesaje con <see cref="WeighingRecord.Product"/> y <see cref="WeighingRecord.Company"/> cargados.</param>
    Task<ErpSendResult> SendAsync(WeighingRecord record, CancellationToken ct);

    /// <summary>Inicia sesión y hace una consulta mínima; devuelve un texto para mostrar o lanza con el motivo.</summary>
    Task<string> TestConnectionAsync(CancellationToken ct);
}

/// <summary>Error del ERP que se muestra tal cual a la persona (credenciales, URL, datos).</summary>
public sealed class ErpException(string message, bool transient, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>true si conviene reintentar más tarde (red, servidor); false si hay que corregir datos o configuración.</summary>
    public bool Transient { get; } = transient;
}
