using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Data;
using Xunit;

namespace PesaControl.Tests;

public class StaticAxleWeighingTests
{
    private static StaticAxleWeighing New() => new(["RS", "2RD", "3RD"]);

    private static WeighingRecord Record(string weights, decimal gross)
    {
        var limit = MopCalculator.Evaluate(MopSettings.CreateDefault(), "RS 2RD 3RD");
        return new WeighingRecord
        {
            TicketNumber = "T-1", StationCode = "T", LicensePlate = "AB1234", WeighInTime = DateTime.Now, GrossWeight = gross,
            MopCode = "690", AxleGroups = "RS 2RD 3RD", LegalMaxKg = limit.LegalMaxKg, OverweightKg = limit.ExcessKg(gross),
            AxleGroupLimits = MopCalculator.FormatGroupLimits(limit), AxleGroupWeights = weights
        };
    }

    [Fact]
    public void Cada_conjunto_es_la_diferencia_y_todos_suman_el_total()
    {
        var axles = New();
        Assert.Null(axles.Capture(6_500m));
        Assert.Null(axles.Capture(23_400m));
        Assert.Null(axles.Capture(44_000m));
        Assert.True(axles.IsComplete);
        Assert.Equal(16_900m, axles.GroupKg(1));

        Assert.Null(axles.Finish(44_020m, out var weights));   // la báscula varió 20 kg
        Assert.Equal([6_500m, 16_900m, 20_620m], weights.Select(w => w.Kg));
        Assert.Equal(44_020m, weights.Sum(w => w.Kg));
        Assert.Equal("RS:6500 2RD:16900 3RD:20620", MopCalculator.FormatGroupWeights(weights));
    }

    [Fact]
    public void No_acepta_bascula_vacia_ni_camion_que_no_avanzo_ni_que_retrocedio()
    {
        var axles = New();
        Assert.Contains("No hay ejes", axles.Capture(20m));
        Assert.Null(axles.Capture(6_500m));
        Assert.Contains("casi no cambió", axles.Capture(6_510m));
        Assert.Contains("bajó", axles.Capture(3_000m));
        Assert.Single(axles.Readings);
    }

    [Fact]
    public void No_cierra_si_falta_un_conjunto_o_si_el_total_cambio()
    {
        var axles = New();
        axles.Capture(6_500m);
        axles.Capture(23_400m);
        Assert.Contains("faltan 1 de 3", axles.Finish(44_000m, out var none));
        Assert.Empty(none);

        axles.Capture(44_000m);
        Assert.NotNull(axles.Finish(44_061m, out _));
        Assert.Null(axles.Finish(43_940m, out _));
    }

    [Fact]
    public void Repetir_el_ultimo_y_camion_que_se_fue()
    {
        var axles = New();
        Assert.False(axles.HasTruckLeft(0));
        axles.Capture(6_500m);
        axles.Capture(15_000m);   // subió solo un eje del conjunto doble
        axles.UndoLast();
        Assert.Null(axles.Capture(23_400m));
        Assert.Equal(16_900m, axles.GroupKg(1));
        Assert.False(axles.HasTruckLeft(23_400m));
        Assert.True(axles.HasTruckLeft(0));
    }

    [Fact]
    public void Un_conjunto_excedido_deja_el_pesaje_fuera_de_norma_aunque_el_total_cumpla()
    {
        var record = Record("RS:6000 2RD:20000 3RD:18000", 44_000m);

        Assert.Equal(0m, record.OverweightKg);
        Assert.True(record.IsOverweight);
        Assert.Equal("2.000 kg en el conjunto 2 (2RD)", MopCalculator.ExcessText(record));

        var lines = MopCalculator.TicketLines(record);
        Assert.Contains(lines, l => l.Contains("2RD") && l.Contains("20.000 kg"));
        Assert.Contains(lines, l => l.Contains("EXCEDE 2.000 kg"));
        Assert.Contains(lines, l => l.StartsWith("FUERA DE NORMA"));
        Assert.DoesNotContain(lines, l => l.Contains("no medido"));

        Assert.False(Record("RS:6500 2RD:16900 3RD:20600", 44_000m).IsOverweight);
        Assert.Contains(MopCalculator.TicketLines(Record("", 44_000m)), l => l.Contains("no medido"));
    }

    [Fact]
    public void Una_sigla_sin_limite_no_desplaza_los_limites_de_las_demas()
    {
        var checks = MopCalculator.CheckGroups("RS:6000 9XX:9000 2RD:20000", "RS:7000 2RD:18000");
        Assert.Null(checks[1].AllowedKg);
        Assert.Equal(2_000m, checks[2].ExcessKg);
    }

    [Fact]
    public async Task Los_pesos_por_conjunto_se_guardan_en_la_base()
    {
        var dir = Directory.CreateTempSubdirectory("ejes").FullName;
        try
        {
            var db = new DatabaseService(Path.Combine(dir, "test.db"));
            await db.InitializeAsync();
            await using (var ctx = db.CreateContext())
            {
                ctx.WeighingRecords.Add(Record("RS:6000 2RD:20000 3RD:18000", 44_000m));
                await ctx.SaveChangesAsync();
            }
            await using (var ctx = db.CreateContext())
                Assert.Equal(20_000m, ctx.WeighingRecords.Single().AxleGroupChecks[1].Kg);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Con_el_simulador_se_pesa_el_camion_completo(int truck, bool overweight)
    {
        var axles = New();
        var start = truck * AxleSimulatorProtocol.CycleSeconds(3);
        var total = 0m;
        // Se toma el peso a mitad de cada detención, como haría el operador.
        for (var s = start; s < start + AxleSimulatorProtocol.CycleSeconds(3); s += 0.5)
        {
            var (kg, moving) = AxleSimulatorProtocol.StateAt(s);
            if (moving || axles.IsComplete || kg - total < StaticAxleWeighing.MinGroupKg) continue;
            Assert.Null(axles.Capture(kg));
            total = kg;
        }

        Assert.Null(axles.Finish(total, out var weights));
        Assert.Equal(AxleSimulatorProtocol.Trucks[truck], weights.Select(w => w.Kg));
        Assert.Equal(overweight, Record(MopCalculator.FormatGroupWeights(weights), total).IsOverweight);
    }
}
