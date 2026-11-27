using Microsoft.EntityFrameworkCore;
using PesaControl.Core.Models;
using PesaControl.Data.Data;

namespace PesaControl.Tests;

/// <summary>La configuración nueva se guarda en el almacén local SQLite del puesto (con las migraciones reales).</summary>
public class AccessSettingsStorageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pesacontrol-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseService _db;

    public AccessSettingsStorageTests()
    {
        _db = new DatabaseService(Path.Combine(_dir, "test.db"));
    }

    [Fact]
    public async Task Automation_defaults_to_off_and_round_trips()
    {
        await _db.InitializeAsync();

        var initial = await _db.GetAccessAutomationAsync();
        Assert.False(initial.Enabled);

        await _db.SaveAccessAutomationAsync(new AccessAutomationSettings
        {
            Enabled = true, OpenBarrierOnExit = false, VehicleThresholdKg = 800, CloseDelaySeconds = 7,
            IdleLightGreen = false, DeviceName = "Entrada"
        });

        var loaded = await _db.GetAccessAutomationAsync();
        Assert.True(loaded.Enabled);
        Assert.False(loaded.OpenBarrierOnExit);
        Assert.Equal(800, loaded.VehicleThresholdKg);
        Assert.Equal(7, loaded.CloseDelaySeconds);
        Assert.False(loaded.IdleLightGreen);
        Assert.Equal("Entrada", loaded.DeviceName);
    }

    [Fact]
    public async Task Modbus_options_are_stored()
    {
        await _db.InitializeAsync();

        await using (var ctx = _db.CreateContext())
        {
            ctx.BarrierConfigs.Add(new BarrierConfig
            {
                Name = "M (Barrera)", ConnectionType = DeviceConnectionType.ModbusTCP, PulseMs = 300, CloseCoilAddress = 7
            });
            ctx.TrafficLightConfigs.Add(new TrafficLightConfig
            {
                Name = "M (Semáforo)", ConnectionType = DeviceConnectionType.ModbusTCP,
                OutputMode = TrafficLightOutputMode.Register, RedCoilAddress = 0, GreenCoilAddress = 9
            });
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = _db.CreateContext())
        {
            var b = await ctx.BarrierConfigs.SingleAsync();
            var t = await ctx.TrafficLightConfigs.SingleAsync();
            Assert.Equal(300, b.PulseMs);
            Assert.Equal(7, b.CloseCoilAddress);
            Assert.Equal(TrafficLightOutputMode.Register, t.OutputMode);
            Assert.Equal(0, t.RedCoilAddress);
            Assert.Equal(9, t.GreenCoilAddress);
        }
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}
