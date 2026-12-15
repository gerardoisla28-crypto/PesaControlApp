namespace PesaControl.Core.Models;

public class Company
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string RUT { get; set; } = "";
    public string Address { get; set; } = "";
    public string Phone { get; set; } = "";
    public bool IsActive { get; set; } = true;
    /// <summary>Código del socio de negocio en el ERP (CardCode en SAP Business One, proveedor o cliente en S/4HANA).</summary>
    public string? ErpCode { get; set; }
}
