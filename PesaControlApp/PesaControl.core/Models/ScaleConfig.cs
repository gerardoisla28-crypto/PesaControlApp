using System.ComponentModel.DataAnnotations.Schema;

namespace PesaControl.Core.Models;

public class ScaleConfig
{
    public int Id { get; set; }
    public string Name { get; set; } = "Báscula 1";
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }

    public ProtocolType ProtocolType { get; set; } = ProtocolType.Serial;
    public string PortName { get; set; } = "COM1";
    public int BaudRate { get; set; } = 9600;
    public int Parity { get; set; } = 0;
    public int DataBits { get; set; } = 8;
    public int StopBits { get; set; } = 1;

    public string IpAddress { get; set; } = "";
    public int TcpPort { get; set; } = 502;

    public byte SlaveId { get; set; } = 1;
    public ushort RegisterAddress { get; set; } = 0;
    public int ReadIntervalMs { get; set; } = 200;

    // Decimales que muestra el visor de esta báscula: -1 = automático (se detectan del texto ASCII), 0 a 3 = fijo; los pesos se muestran igual en toda la app.
    public int WeightDecimals { get; set; } = -1;
    /// <summary>
    /// Parámetros de los protocolos configurables. No es una columna: se guarda como JSON en SystemConfigs
    /// (clave scale_options_{Id}) para no cambiar el esquema de la base de datos.
    /// </summary>
    [NotMapped]
    public ProtocolOptions? Options { get; set; }

    /// <summary>
    /// Estabilidad calculada por la app, además de la que informa el visor: el peso no debe variar más de
    /// <see cref="StabilityToleranceKg"/> durante <see cref="StabilitySeconds"/>. Se guarda en SystemConfigs
    /// (clave scale_stability_{Id}). Sirve para visores que dicen "estable" siempre (Modbus sin registro de estado).
    /// </summary>
    [NotMapped]
    public decimal StabilityToleranceKg { get; set; } = StabilityDefaults.ToleranceKg;
    [NotMapped]
    public decimal StabilitySeconds { get; set; } = StabilityDefaults.Seconds;

    public CommunicationConfig ToCommunicationConfig() => new()
    {
        Type = ProtocolType,
        PortName = PortName,
        BaudRate = BaudRate,
        Parity = Parity,
        DataBits = DataBits,
        StopBits = StopBits,
        IpAddress = IpAddress,
        TcpPort = TcpPort,
        SlaveId = SlaveId,
        RegisterAddress = RegisterAddress,
        ReadIntervalMs = ReadIntervalMs,
        Options = Options,
        StabilityToleranceKg = StabilityToleranceKg,
        StabilitySeconds = StabilitySeconds
    };
}

/// <summary>Valores por defecto y límites de la estabilidad calculada por la app.</summary>
public static class StabilityDefaults
{
    public const decimal ToleranceKg = 10m;
    public const decimal Seconds = 1m;
    public const decimal MaxToleranceKg = 1000m;
    public const decimal MaxSeconds = 10m;

    public static string Format(decimal toleranceKg, decimal seconds)
        => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{toleranceKg};{seconds}");

    /// <summary>Lee "tolerancia;segundos". Si el texto no es válido devuelve los valores por defecto.</summary>
    public static (decimal ToleranceKg, decimal Seconds) Parse(string? text)
    {
        var parts = (text ?? "").Split(';');
        if (parts.Length == 2
            && decimal.TryParse(parts[0], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var tol)
            && decimal.TryParse(parts[1], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var secs)
            && tol is >= 0 and <= MaxToleranceKg && secs is >= 0 and <= MaxSeconds)
            return (tol, secs);
        return (ToleranceKg, Seconds);
    }
}
