using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Data;

namespace PesaControl.Data.Services;

public class LocalWeighingDataService : IWeighingDataService
{
    private readonly DatabaseService _db;

    public LocalWeighingDataService(DatabaseService db)
    {
        _db = db;
    }

    // El número se asigna en la misma transacción que guarda el pesaje: si el guardado falla, el contador
    // se revierte con él y la serie del puesto no queda con huecos.
    public async Task<WeighingRecord> CreateAsync(WeighingRecord record)
    {
        var stationCode = await _db.GetStationCodeAsync()
            ?? throw new InvalidOperationException("El código de puesto no está configurado.");

        using var ctx = _db.CreateContext();
        await using var transaction = await ctx.Database.BeginTransactionAsync();

        record.StationCode = stationCode;
        record.TicketNumber = await NextTicketNumberAsync(ctx, stationCode);
        ctx.WeighingRecords.Add(record);
        await ctx.SaveChangesAsync();

        await transaction.CommitAsync();
        return record;
    }

    // Un solo INSERT ... ON CONFLICT incrementa el contador de la serie (puesto y mes) de forma atómica.
    // Si el contador aún no existe (por ejemplo, tras restaurar un respaldo), parte del mayor número ya usado.
    private static async Task<string> NextTicketNumberAsync(AppDbContext ctx, string stationCode)
    {
        var prefix = $"{stationCode}-{DateTime.Now.Year}-{DateTime.Now.Month:D2}-";

        var connection = ctx.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = ctx.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = """
            INSERT INTO "TicketCounters" ("Prefix", "LastNumber")
            VALUES (@prefix, COALESCE((
                SELECT MAX(CAST(substr("TicketNumber", length(@prefix) + 1) AS integer))
                FROM "WeighingRecords"
                WHERE "TicketNumber" GLOB (@prefix || '[0-9]*')), 0) + 1)
            ON CONFLICT ("Prefix") DO UPDATE SET "LastNumber" = "TicketCounters"."LastNumber" + 1
            RETURNING "LastNumber"
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "prefix";
        parameter.Value = prefix;
        command.Parameters.Add(parameter);

        var next = Convert.ToInt32(await command.ExecuteScalarAsync());
        return $"{prefix}{next:D4}";
    }

    // Las fotos no se tocan aquí: se guardan aparte (SetPhotosAsync) y en segundo plano. Si se escribieran,
    // una copia del registro leída antes de terminar la foto de entrada la borraría al cerrar la salida.
    public async Task UpdateAsync(WeighingRecord record)
    {
        using var ctx = _db.CreateContext();
        var entry = ctx.WeighingRecords.Update(record);
        entry.Property(w => w.PhotoPath).IsModified = false;
        entry.Property(w => w.PhotoPathExit).IsModified = false;
        await ctx.SaveChangesAsync();
    }

    public async Task SetPhotosAsync(int recordId, bool exit, string? photos)
    {
        using var ctx = _db.CreateContext();
        var record = await ctx.WeighingRecords.FirstOrDefaultAsync(w => w.Id == recordId)
            ?? throw new InvalidOperationException($"No se encontró el pesaje {recordId} para asociarle las fotos.");
        if (exit) record.PhotoPathExit = photos;
        else record.PhotoPath = photos;
        await ctx.SaveChangesAsync();
    }

    // Se relee de la base en vez de guardar la copia de la pantalla: si el pesaje ya se cerró, no se pisa.
    public async Task<WeighingRecord> CancelAsync(int recordId, string reason, string cancelledBy)
    {
        var text = reason?.Trim() ?? "";
        if (text.Length == 0)
            throw new ArgumentException("Indique el motivo de la anulación.", nameof(reason));
        var user = cancelledBy?.Trim() ?? "";

        using var ctx = _db.CreateContext();
        var record = await ctx.WeighingRecords
            .Include(w => w.Product)
            .Include(w => w.Company)
            .FirstOrDefaultAsync(w => w.Id == recordId)
            ?? throw new InvalidOperationException("No se encontró el pesaje que se quiere anular.");
        if (record.Status is WeighingStatus.Completed or WeighingStatus.Cancelled)
            throw new InvalidOperationException($"El pesaje {record.TicketNumber} ya está "
                + (record.Status == WeighingStatus.Completed ? "completado." : "anulado."));

        record.Status = WeighingStatus.Cancelled;
        record.CancelReason = text.Length <= CancelReasons.MaxLength ? text : text[..CancelReasons.MaxLength];
        record.CancelledBy = user.Length <= 100 ? user : user[..100];
        record.CancelledAt = DateTime.Now;
        await ctx.SaveChangesAsync();
        return record;
    }

    public async Task<WeighingRecord> CorrectPlateAsync(int recordId, string newPlate, string correctedBy)
    {
        var plate = PlateCorrection.Normalize(newPlate);
        if (plate.Length == 0)
            throw new ArgumentException("Escriba la patente.", nameof(newPlate));
        if (plate.Length > PlateCorrection.MaxPlateLength)
            throw new ArgumentException($"La patente no puede tener más de {PlateCorrection.MaxPlateLength} caracteres.", nameof(newPlate));

        using var ctx = _db.CreateContext();
        var record = await ctx.WeighingRecords
            .Include(w => w.Product)
            .Include(w => w.Company)
            .FirstOrDefaultAsync(w => w.Id == recordId)
            ?? throw new InvalidOperationException("No se encontró el pesaje.");
        if (record.Status != WeighingStatus.WeighingIn)
            throw new InvalidOperationException($"El pesaje {record.TicketNumber} ya no está en planta: la patente no se puede corregir.");
        if (record.LicensePlate == plate) return record;

        // Dos pesajes abiertos con la misma patente no se podrían distinguir en la 2ª pesada.
        var other = await ctx.WeighingRecords.AsNoTracking()
            .FirstOrDefaultAsync(w => w.LicensePlate == plate && w.Status == WeighingStatus.WeighingIn && w.Id != recordId);
        if (other is not null)
            throw new InvalidOperationException($"La patente {plate} ya tiene un pesaje abierto ({other.TicketNumber}).");

        record.Notes = PlateCorrection.AppendNote(record.Notes, record.LicensePlate, plate, correctedBy.Trim(), DateTime.Now);
        record.LicensePlate = plate;
        await ctx.SaveChangesAsync();
        return record;
    }

    public async Task<WeighingRecord?> GetByIdAsync(int id)
    {
        using var ctx = _db.CreateContext();
        return await ctx.WeighingRecords
            .Include(w => w.Product)
            .Include(w => w.Company)
            .FirstOrDefaultAsync(w => w.Id == id);
    }

    public async Task<WeighingRecord?> GetByTicketNumberAsync(string ticketNumber)
    {
        using var ctx = _db.CreateContext();
        return await ctx.WeighingRecords
            .Include(w => w.Product)
            .Include(w => w.Company)
            .FirstOrDefaultAsync(w => w.TicketNumber == ticketNumber);
    }

    public async Task<WeighingRecord?> GetActiveByPlateAsync(string plate)
    {
        using var ctx = _db.CreateContext();
        return await ctx.WeighingRecords
            .Include(w => w.Product)
            .Include(w => w.Company)
            .Where(w => w.LicensePlate == plate && w.Status == WeighingStatus.WeighingIn)
            .OrderByDescending(w => w.WeighInTime)
            .FirstOrDefaultAsync();
    }

    public async Task<List<WeighingRecord>> GetActiveAsync()
    {
        using var ctx = _db.CreateContext();
        return await ctx.WeighingRecords
            .Include(w => w.Product)
            .Include(w => w.Company)
            .Where(w => w.Status == WeighingStatus.WeighingIn || w.Status == WeighingStatus.WeighingOut)
            .OrderByDescending(w => w.WeighInTime)
            .ToListAsync();
    }

    public async Task<List<WeighingRecord>> GetTodayAsync()
    {
        using var ctx = _db.CreateContext();
        return await ctx.WeighingRecords
            .Include(w => w.Product)
            .Include(w => w.Company)
            .Where(w => w.WeighInTime >= DateTime.Today)
            .OrderByDescending(w => w.WeighInTime)
            .ToListAsync();
    }

    public async Task<List<Product>> GetProductsAsync()
    {
        using var ctx = _db.CreateContext();
        return await ctx.Products.OrderBy(p => p.Name).ToListAsync();
    }

    public async Task<List<Company>> GetCompaniesAsync()
    {
        using var ctx = _db.CreateContext();
        return await ctx.Companies.OrderBy(c => c.Name).ToListAsync();
    }

    public async Task<List<Operator>> GetOperatorsAsync()
    {
        using var ctx = _db.CreateContext();
        return await ctx.Operators.Include(o => o.Company).OrderBy(o => o.FullName).ToListAsync();
    }

    public async Task<List<Driver>> GetDriversAsync()
    {
        using var ctx = _db.CreateContext();
        return await ctx.Drivers.Include(d => d.Company).OrderBy(d => d.FullName).ToListAsync();
    }
}
