using PesaControl.Core.Models;
using PesaControl.Data.Data;

namespace PesaControl.Tests;

public class MopRulesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pesacontrol-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Rodado_690_suma_sus_conjuntos_y_respeta_el_tope_total()
    {
        var settings = MopSettings.CreateDefault();

        var limit = MopCalculator.Evaluate(settings, "RS 2RD 3RD");

        Assert.True(limit.IsComplete);
        Assert.Equal(7_000m + 18_000m + 25_000m, limit.SumOfGroupsKg);
        Assert.Equal(45_000m, limit.LegalMaxKg); // la suma (50 t) supera el tope de 45 t
        Assert.Equal(0m, limit.ExcessKg(44_990m));
        Assert.Equal(1_230m, limit.ExcessKg(46_230m));
    }

    [Fact]
    public void Camion_simple_queda_limitado_por_sus_ejes_y_suma_tolerancias()
    {
        var settings = MopSettings.CreateDefault();
        settings.Groups.Single(g => g.Code == "RD").ToleranceKg = 500m;

        var limit = MopCalculator.Evaluate(settings, "rs-rd");

        Assert.Equal(["RS", "RD"], limit.Groups.Select(g => g.Code));
        Assert.Equal(18_500m, limit.LegalMaxKg);
    }

    [Fact]
    public void Una_sigla_desconocida_deja_el_calculo_incompleto()
    {
        var limit = MopCalculator.Evaluate(MopSettings.CreateDefault(), "RS 9XX");

        Assert.False(limit.IsComplete);
        Assert.Equal(["9XX"], limit.UnknownCodes);
        Assert.Equal(7_000m, limit.LegalMaxKg);
    }

    [Fact]
    public void El_ticket_declara_el_exceso_y_la_nota_del_decreto()
    {
        var record = new WeighingRecord { MopCode = "690", AxleGroups = "RS 2RD 3RD", LegalMaxKg = 45_000m, OverweightKg = 1_230m };

        var lines = MopCalculator.TicketLines(record);

        Assert.Contains(lines, l => l.Contains("690 RS 2RD 3RD"));
        Assert.Contains(lines, l => l.StartsWith("FUERA DE NORMA") && l.Contains("1.230 kg"));
        Assert.Contains(MopCalculator.CertificateNote, lines);
        Assert.Empty(MopCalculator.TicketLines(new WeighingRecord()));
    }

    [Fact]
    public void El_ticket_lleva_los_datos_del_certificado()
    {
        var limit = MopCalculator.Evaluate(MopSettings.CreateDefault(), "RS 2RD 3RD");
        var record = new WeighingRecord
        {
            MopCode = "690", AxleGroups = "RS 2RD 3RD", LegalMaxKg = limit.LegalMaxKg, OverweightKg = 0,
            AxleGroupLimits = MopCalculator.FormatGroupLimits(limit), DispatchGuide = "123456",
            Company = new Company { Name = "Áridos Sur", RUT = "76.123.456-7", Address = "Ruta 5 km 10" }
        };

        Assert.Equal("RS:7000 2RD:18000 3RD:25000", record.AxleGroupLimits);
        var lines = MopCalculator.TicketLines(record);
        Assert.Contains(lines, l => l.Contains("2RD") && l.Contains("18.000 kg"));
        Assert.Contains(lines, l => l.Contains("no medido"));
        Assert.Contains("Dentro de norma", lines);

        var header = MopCalculator.CertificateHeaderLines(record, "B-01", "Planta Lampa");
        Assert.Contains(header, l => l.Contains("76.123.456-7"));
        Assert.Contains(header, l => l.Contains("Ruta 5 km 10"));
        Assert.Contains(header, l => l.Contains("123456"));
        Assert.Contains(header, l => l.Contains("B-01"));
        Assert.Contains(header, l => l.Contains("Planta Lampa"));
        Assert.Empty(MopCalculator.CertificateHeaderLines(new WeighingRecord(), "", null));
    }

    [Fact]
    public async Task La_configuracion_se_guarda_en_el_puesto()
    {
        var db = new DatabaseService(Path.Combine(_dir, "test.db"));
        await db.InitializeAsync();

        var initial = await db.GetMopSettingsAsync();
        Assert.False(initial.Enabled);
        Assert.Contains(initial.Rodados, r => r.Code == "690");

        initial.Enabled = true;
        initial.MaxGrossKg = 44_000m;
        initial.Groups.Add(new AxleGroupRule { Code = "5RD", Description = "Prueba", LimitKg = 19_000m });
        initial.Rodados = [new RodadoConfig { Code = "999", Name = "Prueba", Groups = "RS 5RD" }];
        await db.SaveMopSettingsAsync(initial);

        var loaded = await db.GetMopSettingsAsync();
        Assert.True(loaded.Enabled);
        Assert.Equal(44_000m, loaded.MaxGrossKg);
        Assert.Equal(MopSettings.CreateDefault().Groups.Count + 1, loaded.Groups.Count);
        Assert.Equal("RS", loaded.Groups[0].Code);   // conserva el orden
        Assert.Single(loaded.Rodados);
        Assert.Equal(26_000m, MopCalculator.Evaluate(loaded, loaded.Rodados[0].Groups).LegalMaxKg);

        // El pesaje guarda el resultado del control (columnas nuevas de la migración AddMopAxleCheck).
        await using (var ctx = db.CreateContext())
        {
            ctx.WeighingRecords.Add(new WeighingRecord
            {
                TicketNumber = "T-1", StationCode = "T", LicensePlate = "AB1234", WeighInTime = DateTime.Now,
                GrossWeight = 46_000m, DispatchGuide = "G-77", AxleGroupLimits = "RS:7000", MopCode = "690", AxleGroups = "RS 2RD 3RD", LegalMaxKg = 45_000m, OverweightKg = 1_000m
            });
            await ctx.SaveChangesAsync();
        }
        await using (var ctx = db.CreateContext())
        {
            var saved = ctx.WeighingRecords.Single();
            Assert.True(saved.IsOverweight);
            Assert.Equal(1_000m, saved.OverweightKg);
            Assert.Equal("G-77", saved.DispatchGuide);
        }
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
