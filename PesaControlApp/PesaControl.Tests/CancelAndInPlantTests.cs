using PesaControl.Core.Models;
using PesaControl.Data.Data;
using PesaControl.Data.Services;
using Xunit;

namespace PesaControl.Tests;

/// <summary>Anular con motivo y lista de camiones en planta.</summary>
public class CancelAndInPlantTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pesa-anular-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseService _db;
    private readonly LocalWeighingDataService _service;

    public CancelAndInPlantTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new DatabaseService(Path.Combine(_dir, "test.db"));
        _service = new LocalWeighingDataService(_db);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task<int> AddAsync(string ticket, WeighingStatus status, DateTime weighIn)
    {
        await using var ctx = _db.CreateContext();
        var record = new WeighingRecord
        {
            TicketNumber = ticket, StationCode = "P01", LicensePlate = "ABCD12", WeighInTime = weighIn,
            GrossWeight = 38000, Status = status
        };
        ctx.WeighingRecords.Add(record);
        await ctx.SaveChangesAsync();
        return record.Id;
    }

    [Fact]
    public async Task Anular_guarda_motivo_usuario_y_fecha_y_conserva_el_ticket()
    {
        await _db.InitializeAsync();
        var id = await AddAsync("P01-1", WeighingStatus.WeighingIn, DateTime.Now);

        await _service.CancelAsync(id, "  Pesaje duplicado  ", "Ana Soto");

        var saved = await _service.GetByTicketNumberAsync("P01-1");
        Assert.NotNull(saved);
        Assert.Equal(WeighingStatus.Cancelled, saved.Status);
        Assert.Equal("Pesaje duplicado", saved.CancelReason);
        Assert.Equal("Ana Soto", saved.CancelledBy);
        Assert.NotNull(saved.CancelledAt);
        Assert.StartsWith("Pesaje duplicado · Ana Soto · ", saved.CancellationText);
        Assert.Null(await _service.GetActiveByPlateAsync("ABCD12"));
    }

    [Fact]
    public async Task Anular_sin_motivo_falla_y_el_pesaje_sigue_abierto()
    {
        await _db.InitializeAsync();
        var id = await AddAsync("P01-1", WeighingStatus.WeighingIn, DateTime.Now);

        await Assert.ThrowsAsync<ArgumentException>(() => _service.CancelAsync(id, "  ", "Ana Soto"));

        Assert.Equal(WeighingStatus.WeighingIn, (await _service.GetByIdAsync(id))!.Status);
    }

    [Theory]
    [InlineData(WeighingStatus.Completed)]
    [InlineData(WeighingStatus.Cancelled)]
    public async Task No_se_anula_un_pesaje_ya_cerrado(WeighingStatus status)
    {
        await _db.InitializeAsync();
        var id = await AddAsync("P01-1", status, DateTime.Now);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CancelAsync(id, "Pesaje duplicado", "Ana Soto"));

        var saved = await _service.GetByIdAsync(id);
        Assert.Equal(status, saved!.Status);
        Assert.Null(saved.CancelReason);
    }

    [Fact]
    public async Task En_planta_incluye_camiones_de_dias_anteriores_y_excluye_los_cerrados()
    {
        await _db.InitializeAsync();
        await AddAsync("P01-1", WeighingStatus.WeighingIn, DateTime.Now.AddDays(-2));
        await AddAsync("P01-2", WeighingStatus.WeighingIn, DateTime.Now);
        await AddAsync("P01-3", WeighingStatus.Completed, DateTime.Now);
        await AddAsync("P01-4", WeighingStatus.Cancelled, DateTime.Now);

        var tickets = (await _service.GetActiveAsync()).Select(r => r.TicketNumber).Order();

        Assert.Equal(["P01-1", "P01-2"], tickets);
    }

    [Fact]
    public void El_motivo_se_arma_con_el_detalle_y_otro_exige_explicacion()
    {
        Assert.Null(CancelReasons.Compose(null, "algo"));
        Assert.Null(CancelReasons.Compose(CancelReasons.Other, "  "));
        Assert.Equal("Se volcó la carga", CancelReasons.Compose(CancelReasons.Other, " Se volcó la carga "));
        Assert.Equal("Pesaje duplicado", CancelReasons.Compose("Pesaje duplicado", ""));
        Assert.Equal("Pesaje duplicado: ver P01-7", CancelReasons.Compose("Pesaje duplicado", "ver P01-7"));
        Assert.Equal(CancelReasons.MaxLength, CancelReasons.Compose(CancelReasons.Other, new string('x', 500))!.Length);
    }

    [Fact]
    public void Tiempo_en_planta()
    {
        var now = new DateTime(2026, 12, 16, 15, 0, 0);
        Assert.Equal("recién entró", InPlantTime.Format(now.AddSeconds(-20), now));
        Assert.Equal("recién entró", InPlantTime.Format(now.AddMinutes(5), now));
        Assert.Equal("45 min", InPlantTime.Format(now.AddMinutes(-45), now));
        Assert.Equal("2 h 05 min", InPlantTime.Format(now.AddMinutes(-125), now));
        Assert.Equal("1 día 3 h", InPlantTime.Format(now.AddHours(-27), now));
        Assert.Equal("2 días 0 h", InPlantTime.Format(now.AddHours(-48), now));
        Assert.False(InPlantTime.IsLong(now.AddHours(-11), now));
        Assert.True(InPlantTime.IsLong(now.AddHours(-12), now));
    }
}
