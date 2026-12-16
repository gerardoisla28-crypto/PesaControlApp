using System.Text.Json.Serialization;

namespace PesaControl.Core.Licensing;

/// <summary>Módulos que se venden aparte y necesitan clave de activación.</summary>
public static class PaidModules
{
    /// <summary>Integración con SAP (Business One y S/4HANA).</summary>
    public const string Sap = "sap";

    /// <summary>Varios productos por pesaje (carga mixta).</summary>
    public const string MultiProduct = "productos";

    public static readonly string[] All = [Sap, MultiProduct];

    public static string DisplayName(string module) => module switch
    {
        Sap => "Integración SAP",
        MultiProduct => "Varios productos por pesaje",
        _ => module
    };
}

/// <summary>
/// Contenido firmado de una clave de activación. La clave es <c>PC1.&lt;datos&gt;.&lt;firma&gt;</c>, ambos en
/// base64url; la firma es ECDSA P-256 con SHA-256 hecha con la clave privada del fabricante.
/// </summary>
public sealed class ModuleLicense
{
    [JsonPropertyName("m")] public string Module { get; set; } = "";
    [JsonPropertyName("id")] public string MachineCode { get; set; } = "";
    [JsonPropertyName("c")] public string Customer { get; set; } = "";
    [JsonPropertyName("i")] public DateOnly IssuedOn { get; set; }
    /// <summary>Último día de vigencia; null = sin vencimiento.</summary>
    [JsonPropertyName("e")] public DateOnly? ExpiresOn { get; set; }
}

public enum LicenseState
{
    /// <summary>No hay clave guardada.</summary>
    Missing,
    Valid,
    /// <summary>La clave no se puede leer o su firma no corresponde (alterada o de otro fabricante).</summary>
    Invalid,
    /// <summary>Firma correcta pero emitida para otro equipo.</summary>
    OtherMachine,
    /// <summary>Firma correcta pero para otro módulo.</summary>
    OtherModule,
    Expired
}

public sealed record LicenseCheck(LicenseState State, ModuleLicense? License)
{
    public bool IsValid => State == LicenseState.Valid;

    public string Describe() => State switch
    {
        LicenseState.Missing => "Módulo no activado.",
        LicenseState.Valid => License?.ExpiresOn is { } until
            ? $"Activado para {License.Customer}, vigente hasta el {until:dd-MM-yyyy}."
            : $"Activado para {License?.Customer}, sin vencimiento.",
        LicenseState.Invalid => "La clave no es válida: revise que esté copiada completa.",
        LicenseState.OtherMachine => $"La clave es de otro equipo ({License?.MachineCode}). Pida una clave para el código de este equipo.",
        LicenseState.OtherModule => "La clave es de otro módulo.",
        LicenseState.Expired => $"La clave venció el {License?.ExpiresOn:dd-MM-yyyy}. Pida una renovación.",
        _ => State.ToString()
    };
}
