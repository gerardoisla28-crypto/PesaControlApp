using Microsoft.EntityFrameworkCore;
using PesaControl.Core.Models;
using PesaControl.Data.Data;

namespace PesaControl.Data.Services.Erp;

public sealed record ErpOutboxSummary(int Pending, int Failed, int NeedsReview, int SentToday);

public sealed record ErpProcessResult(int Sent, int Failed, int NeedsReview)
{
    public int Total => Sent + Failed + NeedsReview;
}

/// <summary>
/// Cola de envíos de pesajes al ERP (tabla ErpExports). Encolar es instantáneo y nunca bloquea el pesaje;
/// el envío lo hace <see cref="ProcessDueAsync"/> en segundo plano, con reintentos y espera creciente.
/// </summary>
public class ErpOutboxService
{
    /// <summary>Esperas entre reintentos de una falla pasajera; agotadas, el envío pasa a revisión.</summary>
    public static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(30), TimeSpan.FromHours(1), TimeSpan.FromHours(2), TimeSpan.FromHours(4),
        TimeSpan.FromHours(8), TimeSpan.FromHours(12)
    ];

    private readonly DatabaseService _db;
    private readonly Func<DateTime> _now;

    public ErpOutboxService(DatabaseService db, Func<DateTime>? now = null)
    {
        _db = db;
        _now = now ?? (() => DateTime.Now);
    }

    /// <summary>
    /// Pone en cola un pesaje recién completado. No hace nada si el movimiento no se envía (sin tipo o apagado en la
    /// configuración) o si el pesaje ya está en cola o enviado a ese destino.
    /// </summary>
    public async Task<bool> EnqueueCompletedAsync(int weighingId, SapSettings settings)
    {
        await using var context = _db.CreateContext();
        var record = await context.WeighingRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Id == weighingId);
        if (record is null || record.Status != WeighingStatus.Completed || !settings.SendsMovement(record.MovementType))
            return false;

        var exists = await context.ErpExports.AnyAsync(e => e.WeighingRecordId == weighingId && e.Target == settings.Target
            && e.Event == ErpEvent.Completed && e.Status != ErpExportStatus.Discarded);
        if (exists) return false;

        var now = _now();
        context.ErpExports.Add(new ErpExport
        {
            WeighingRecordId = weighingId,
            Target = settings.Target,
            Event = ErpEvent.Completed,
            CreatedAt = now,
            NextAttemptAt = now
        });
        await context.SaveChangesAsync();
        return true;
    }

    /// <summary>
    /// Un pesaje anulado: lo que aún no salió se descarta; si ya se creó el documento en el ERP, se deja un aviso en
    /// revisión para anularlo allá a mano (el ERP no se revierte solo).
    /// </summary>
    public async Task OnCancelledAsync(int weighingId)
    {
        await using var context = _db.CreateContext();
        var exports = await context.ErpExports.Where(e => e.WeighingRecordId == weighingId && e.Event == ErpEvent.Completed).ToListAsync();
        var now = _now();
        foreach (var e in exports.Where(e => e.Status is ErpExportStatus.Pending or ErpExportStatus.Failed or ErpExportStatus.NeedsReview))
        {
            e.Status = ErpExportStatus.Discarded;
            e.LastError = "Pesaje anulado antes de enviarse.";
        }

        foreach (var sent in exports.Where(e => e.Status == ErpExportStatus.Sent))
        {
            context.ErpExports.Add(new ErpExport
            {
                WeighingRecordId = weighingId,
                Target = sent.Target,
                Event = ErpEvent.Cancelled,
                Status = ErpExportStatus.NeedsReview,
                CreatedAt = now,
                NextAttemptAt = now,
                ExternalDocument = sent.ExternalDocument,
                LastError = $"El pesaje se anuló en {AppBrand.Name} después de enviarse. Anule o revierta en SAP: {sent.ExternalDocument}."
            });
        }
        await context.SaveChangesAsync();
    }

    /// <summary>Envía los pendientes cuyo turno llegó. Devuelve cuántos se enviaron, fallaron o quedaron en revisión.</summary>
    public async Task<ErpProcessResult> ProcessDueAsync(IErpConnector connector, CancellationToken ct, int batchSize = 20)
    {
        int sent = 0, failed = 0, review = 0;
        var now = _now();

        await using var context = _db.CreateContext();
        var due = await context.ErpExports
            .Include(e => e.WeighingRecord).ThenInclude(r => r!.Product)
            .Include(e => e.WeighingRecord).ThenInclude(r => r!.Company)
            .Where(e => e.Target == connector.Target && e.Event == ErpEvent.Completed
                     && (e.Status == ErpExportStatus.Pending || e.Status == ErpExportStatus.Failed)
                     && e.NextAttemptAt <= now)
            .OrderBy(e => e.NextAttemptAt).ThenBy(e => e.Id)
            .Take(batchSize)
            .ToListAsync(ct);

        // Carga mixta: los productos de cada línea, con su código ERP del momento del envío.
        var lineIds = due.Select(e => e.WeighingRecord).OfType<WeighingRecord>()
            .SelectMany(r => r.ProductLineItems).Select(l => l.ProductId).OfType<int>().Distinct().ToList();
        if (lineIds.Count > 0)
        {
            var products = await context.Products.AsNoTracking().Where(p => lineIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            foreach (var r in due.Select(e => e.WeighingRecord).OfType<WeighingRecord>().Where(r => r.HasProductLines))
                r.LineProducts = products;
        }

        foreach (var export in due)
        {
            ct.ThrowIfCancellationRequested();
            var result = await SendOneAsync(connector, export, ct);
            Apply(export, result);
            // Se guarda uno por uno: si la app se cierra a mitad, lo ya enviado no se repite.
            await context.SaveChangesAsync(CancellationToken.None);

            switch (export.Status)
            {
                case ErpExportStatus.Sent: sent++; break;
                case ErpExportStatus.NeedsReview: review++; break;
                default: failed++; break;
            }

            // Si el servidor no responde, no tiene sentido probar el resto ahora.
            if (result.Outcome == ErpSendOutcome.RetryLater) break;
        }

        return new ErpProcessResult(sent, failed, review);
    }

    private static async Task<ErpSendResult> SendOneAsync(IErpConnector connector, ErpExport export, CancellationToken ct)
    {
        var record = export.WeighingRecord;
        if (record is null) return ErpSendResult.Review("El pesaje ya no existe.");
        if (record.Status != WeighingStatus.Completed) return ErpSendResult.Review("El pesaje no está completado.");

        try
        {
            return await connector.SendAsync(record, ct);
        }
        catch (ErpException ex)
        {
            return ex.Transient ? ErpSendResult.Retry(ex.Message) : ErpSendResult.Review(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return ErpSendResult.Retry($"No se pudo conectar con el servidor: {ex.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return ErpSendResult.Retry("El servidor no respondió a tiempo.");
        }
    }

    private void Apply(ErpExport export, ErpSendResult result)
    {
        var now = _now();
        export.Attempts++;
        switch (result.Outcome)
        {
            case ErpSendOutcome.Sent:
                export.Status = ErpExportStatus.Sent;
                export.SentAt = now;
                export.ExternalDocument = Truncate(result.Document, 100);
                export.LastError = null;
                break;
            case ErpSendOutcome.NeedsReview:
                export.Status = ErpExportStatus.NeedsReview;
                export.LastError = Truncate(result.Error, 1000);
                break;
            default:
                var exhausted = export.Attempts > RetryDelays.Length;
                export.Status = exhausted ? ErpExportStatus.NeedsReview : ErpExportStatus.Failed;
                export.LastError = Truncate(exhausted ? $"Sin éxito tras {export.Attempts} intentos. Último error: {result.Error}" : result.Error, 1000);
                export.NextAttemptAt = now + RetryDelays[Math.Min(export.Attempts - 1, RetryDelays.Length - 1)];
                break;
        }
    }

    /// <summary>Vuelve a poner en cola (para ahora) un envío fallido o en revisión, después de corregir los datos.</summary>
    public async Task RetryAsync(int exportId)
    {
        await using var context = _db.CreateContext();
        var export = await context.ErpExports.FirstOrDefaultAsync(e => e.Id == exportId);
        if (export is null || export.Event != ErpEvent.Completed || export.Status == ErpExportStatus.Sent) return;
        export.Status = ErpExportStatus.Pending;
        export.Attempts = 0;
        export.NextAttemptAt = _now();
        await context.SaveChangesAsync();
    }

    /// <summary>Saca de la cola un envío que no se hará (p. ej. ya se registró a mano en SAP), o cierra un aviso de anulación.</summary>
    public async Task DiscardAsync(int exportId)
    {
        await using var context = _db.CreateContext();
        var export = await context.ErpExports.FirstOrDefaultAsync(e => e.Id == exportId);
        if (export is null || export.Status == ErpExportStatus.Sent) return;
        export.Status = ErpExportStatus.Discarded;
        await context.SaveChangesAsync();
    }

    /// <summary>Lo que no está enviado ni descartado, más lo enviado recientemente, para la pantalla de la cola.</summary>
    public async Task<List<ErpExport>> GetRecentAsync(int sentDays = 7, int limit = 300)
    {
        var since = _now().AddDays(-sentDays);
        await using var context = _db.CreateContext();
        return await context.ErpExports.AsNoTracking()
            .Include(e => e.WeighingRecord)
            .Where(e => (e.Status != ErpExportStatus.Sent && e.Status != ErpExportStatus.Discarded) || e.CreatedAt >= since)
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .Take(limit)
            .ToListAsync();
    }

    public async Task<ErpOutboxSummary> GetSummaryAsync()
    {
        var today = _now().Date;
        await using var context = _db.CreateContext();
        var counts = await context.ErpExports
            .Where(e => e.Status != ErpExportStatus.Discarded && (e.Status != ErpExportStatus.Sent || e.SentAt >= today))
            .GroupBy(e => e.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync();
        int Count(ErpExportStatus s) => counts.FirstOrDefault(c => c.Key == s)?.Count ?? 0;
        return new ErpOutboxSummary(Count(ErpExportStatus.Pending), Count(ErpExportStatus.Failed),
            Count(ErpExportStatus.NeedsReview), Count(ErpExportStatus.Sent));
    }

    private static string? Truncate(string? text, int max) => text is { Length: > 0 } && text.Length > max ? text[..max] : text;
}
