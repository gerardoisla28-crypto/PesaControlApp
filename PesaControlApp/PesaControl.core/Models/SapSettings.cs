namespace PesaControl.Core.Models;

public enum SapEdition
{
    /// <summary>SAP Business One: Service Layer (REST/JSON).</summary>
    BusinessOne,
    /// <summary>SAP S/4HANA: API OData estándar.</summary>
    S4Hana
}

public enum SapQuantityUnit
{
    Kilograms,
    Tonnes
}

/// <summary>
/// Configuración del módulo SAP de este puesto (Configuración › SAP). Se guarda en SystemConfigs con claves
/// <c>sap_*</c>; la contraseña va cifrada con DPAPI. El módulo solo envía si además tiene clave de activación válida.
/// </summary>
public class SapSettings
{
    /// <summary>Envío automático encendido (con el módulo activado).</summary>
    public bool Enabled { get; set; }
    public SapEdition Edition { get; set; } = SapEdition.BusinessOne;

    /// <summary>Dirección del servicio, p. ej. <c>https://sap-b1:50000</c> (Business One) o <c>https://s4.empresa.cl</c> (S/4HANA).</summary>
    public string ServiceUrl { get; set; } = "";
    /// <summary>Base de datos de la empresa en Business One (CompanyDB).</summary>
    public string CompanyDb { get; set; } = "";
    /// <summary>Mandante de S/4HANA (sap-client), p. ej. 100. Vacío = el predeterminado del sistema.</summary>
    public string Client { get; set; } = "";
    public string UserName { get; set; } = "";
    /// <summary>Contraseña en claro solo en memoria; en la base se guarda cifrada.</summary>
    public string Password { get; set; } = "";

    /// <summary>Business One: almacén para recepciones y despachos sin documento base.</summary>
    public string WarehouseCode { get; set; } = "";
    /// <summary>S/4HANA: centro (Plant).</summary>
    public string Plant { get; set; } = "";
    /// <summary>S/4HANA: almacén (Storage Location).</summary>
    public string StorageLocation { get; set; } = "";

    /// <summary>Unidad en que SAP recibe la cantidad: el neto se convierte desde kilos.</summary>
    public SapQuantityUnit Unit { get; set; } = SapQuantityUnit.Kilograms;

    /// <summary>
    /// Huella SHA-256 del certificado del servidor SAP, para aceptar un certificado propio (autofirmado) sin
    /// desactivar la verificación. Vacío = solo certificados de confianza de Windows.
    /// </summary>
    public string CertificateThumbprint { get; set; } = "";

    public bool SendReceipts { get; set; } = true;
    public bool SendDispatches { get; set; } = true;

    /// <summary>Destino que se anota en la cola de envíos.</summary>
    public string Target => Edition == SapEdition.S4Hana ? "sap-s4" : "sap-b1";

    /// <summary>Convierte el neto en kilos a la unidad configurada (3 decimales).</summary>
    public decimal ToSapQuantity(decimal kg)
        => Unit == SapQuantityUnit.Tonnes ? Math.Round(kg / 1000m, 3) : Math.Round(kg, 3);

    public bool SendsMovement(MovementType type) => type switch
    {
        MovementType.Receipt => SendReceipts,
        MovementType.Dispatch => SendDispatches,
        _ => false
    };
}
