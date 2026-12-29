using PesaControl.Core.Models;

namespace PesaControl.Tests;

public class WeighingObservationsTests
{
    [Fact]
    public void Se_limpian_espacios_y_saltos_de_linea_y_vacio_es_null()
    {
        Assert.Null(WeighingObservations.Normalize("   \r\n "));
        Assert.Equal("Carga húmeda, revisar lona", WeighingObservations.Normalize("  Carga húmeda,\r\n  revisar   lona "));
        Assert.Equal(WeighingObservations.MaxLength, WeighingObservations.Normalize(new string('x', 600))!.Length);
    }

    [Theory]
    [InlineData("", "", "")]
    [InlineData("Lona rota", "", "Lona rota")]
    [InlineData("", "Sello 1234", "Sello 1234")]
    [InlineData("Lona rota", "Lona rota", "Lona rota")]
    [InlineData("Lona rota", "Lona rota, sello 1234", "Lona rota, sello 1234")]
    [InlineData("Lona rota, sello 1234", "sello 1234", "Lona rota, sello 1234")]
    [InlineData("Lona rota", "Sello 1234", "Lona rota Sello 1234")]
    public void En_la_segunda_pesada_no_se_pierde_lo_ya_guardado(string existing, string typed, string expected)
    {
        Assert.Equal(expected, WeighingObservations.Merge(existing, typed));
    }

    [Fact]
    public void Ticket_sin_observaciones_no_agrega_renglones()
    {
        Assert.Empty(WeighingObservations.TicketLines(new WeighingRecord { Notes = "  " }, 32));
    }

    [Fact]
    public void Ticket_corta_las_observaciones_por_palabras_al_ancho_del_papel()
    {
        var record = new WeighingRecord
        {
            Notes = "Camión llega con lona rota; se informa al transportista. Código ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"
        };

        var lines = WeighingObservations.TicketLines(record, 32);

        Assert.Equal("Observaciones:", lines[0]);
        Assert.All(lines, l => Assert.True(l.Length <= 32, $"«{l}» pasa de 32"));
        Assert.Equal("Camión llega con lona rota; se", lines[1]);
        Assert.Equal("ABCDEFGHIJKLMNOPQRSTUVWXYZ012345", lines[^2]); // palabra más larga que el renglón: se parte
        Assert.Equal("6789", lines[^1]);
        Assert.Equal(record.Notes.Replace(" ", ""), string.Concat(lines.Skip(1)).Replace(" ", ""));
    }
}
