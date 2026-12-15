namespace PesaControl.Core.Models;

public class TicketTemplate
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Header { get; set; } = "";
    public string Footer { get; set; } = "";
    public byte[]? Logo { get; set; }
    public int WidthMM { get; set; } = 80;

    // Datos de la balanza para el certificado (Configuración › Tickets). No son columnas: se toman de SystemConfigs al imprimir.
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string ScaleNumber { get; set; } = "";
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string ScaleLocation { get; set; } = "";
}
