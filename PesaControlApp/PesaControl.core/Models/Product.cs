namespace PesaControl.Core.Models;

public class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
    /// <summary>Código del material en el ERP (ItemCode en SAP Business One, Material en S/4HANA).</summary>
    public string? ErpCode { get; set; }
}
