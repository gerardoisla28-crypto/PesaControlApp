using Microsoft.EntityFrameworkCore;
using PesaControl.Core.Models;
using PesaControl.Data.Data;
using Xunit;

namespace PesaControl.Tests;

/// <summary>Tipo de pesaje: qué pasada es el bruto y cuál la tara, y que se guarde en la base local.</summary>
public class WeighingTypeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pesa-tipo-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseService _db;

    public WeighingTypeTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new DatabaseService(Path.Combine(_dir, "test.db"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Recepcion_la_primera_pesada_es_el_bruto()
    {
        var open = new WeighingRecord { WeighingType = WeighingType.Reception, GrossWeight = 38450, Status = WeighingStatus.WeighingIn };
        Assert.Equal(38450m, open.GrossKg);
        Assert.Null(open.TareKg);

        open.TareWeight = 14210; open.WeighOutTime = DateTime.Now; open.Status = WeighingStatus.Completed;
        Assert.Equal(38450m, open.GrossKg);
        Assert.Equal(14210m, open.TareKg);
    }

    [Fact]
    public void Despacho_la_primera_pesada_es_la_tara()
    {
        var open = new WeighingRecord { WeighingType = WeighingType.Dispatch, GrossWeight = 14210, Status = WeighingStatus.WeighingIn };
        Assert.Null(open.GrossKg);
        Assert.Equal(14210m, open.TareKg);
        Assert.Equal("—", open.GrossWeightText);

        open.TareWeight = 38450; open.WeighOutTime = DateTime.Now; open.Status = WeighingStatus.Completed;
        Assert.Equal(38450m, open.GrossKg);
        Assert.Equal(14210m, open.TareKg);
    }

    [Fact]
    public void Pesada_unica_no_tiene_tara()
    {
        var r = new WeighingRecord { WeighingType = WeighingType.Test, IsSinglePass = true, GrossWeight = 20000, NetWeight = 20000, Status = WeighingStatus.Completed, WeighOutTime = DateTime.Now };
        Assert.Equal(20000m, r.GrossKg);
        Assert.Null(r.TareKg);
        Assert.Equal("Prueba", r.WeighingTypeText);
        Assert.Equal("Servicio (pesada única)", new WeighingRecord { WeighingType = WeighingType.Service, IsSinglePass = true }.WeighingTypeText);
    }

    [Fact]
    public void Solo_recepcion_y_despacho_van_al_ERP()
    {
        Assert.Equal(MovementType.Receipt, WeighingTypes.Movement(WeighingType.Reception));
        Assert.Equal(MovementType.Dispatch, WeighingTypes.Movement(WeighingType.Dispatch));
        Assert.Equal(MovementType.None, WeighingTypes.Movement(WeighingType.Service));
        Assert.Equal(MovementType.None, WeighingTypes.Movement(WeighingType.Test));
    }

    [Fact]
    public async Task El_tipo_se_guarda_en_la_base_local()
    {
        await _db.InitializeAsync();
        int id;
        await using (var ctx = _db.CreateContext())
        {
            var r = new WeighingRecord
            {
                TicketNumber = "P01-1", StationCode = "P01", LicensePlate = "ABCD12", WeighInTime = DateTime.Now,
                WeighingType = WeighingType.Service, IsSinglePass = true, GrossWeight = 1000, NetWeight = 1000,
                Status = WeighingStatus.Completed
            };
            ctx.WeighingRecords.Add(r);
            await ctx.SaveChangesAsync();
            id = r.Id;
        }

        await using (var ctx = _db.CreateContext())
        {
            var loaded = await ctx.WeighingRecords.SingleAsync(r => r.Id == id);
            Assert.Equal(WeighingType.Service, loaded.WeighingType);
            Assert.True(loaded.IsSinglePass);
        }
    }
}
