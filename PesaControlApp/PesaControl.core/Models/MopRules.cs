using System.Globalization;

namespace PesaControl.Core.Models;

/// <summary>Grupo de ejes (sigla RS, RD, 2RD…) con su peso máximo legal y la tolerancia que aplica la planta.</summary>
public sealed class AxleGroupRule
{
    public string Code { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal LimitKg { get; set; }
    public decimal ToleranceKg { get; set; }
}

/// <summary>
/// Configuración de rodado: código de la clasificación MOP (p. ej. 690), nombre y la secuencia de grupos
/// de adelante hacia atrás (p. ej. "RS 2RD 3RD").
/// </summary>
public sealed class RodadoConfig
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Groups { get; set; } = "";

    public string Display => string.Join(" · ", new[] { Code, Name, Groups }.Where(x => !string.IsNullOrWhiteSpace(x)));
}

/// <summary>
/// Reglas de peso por eje del puesto (D.S. MOP 158/1980 de Chile). Las cifras de fábrica son las de la Tabla I
/// del decreto según el Manual de Autorizaciones para Transportes Especiales de Vialidad (v2018). El peso total
/// máximo es 45 t; un semirremolque de eje trasero simple o doble con menos de 15 m entre ejes extremos tiene
/// 39 t (menos de 13 m) o 42 t (13 a 15 m): ese caso se ajusta con el tope del rodado.
/// </summary>
public sealed class MopSettings
{
    public bool Enabled { get; set; }
    /// <summary>Peso bruto total máximo de cualquier vehículo.</summary>
    public decimal MaxGrossKg { get; set; } = 45_000m;
    public decimal MaxGrossToleranceKg { get; set; }
    public List<AxleGroupRule> Groups { get; set; } = [];
    public List<RodadoConfig> Rodados { get; set; } = [];

    public static MopSettings CreateDefault() => new()
    {
        Enabled = false,
        MaxGrossKg = 45_000m,
        Groups =
        [
            new() { Code = "RS", Description = "Eje simple, rueda simple", LimitKg = 7_000m },
            new() { Code = "RD", Description = "Eje simple, rueda doble", LimitKg = 11_000m },
            new() { Code = "2RS", Description = "Eje doble (tándem), rueda simple", LimitKg = 14_000m },
            new() { Code = "2RD", Description = "Eje doble (tándem), rueda doble", LimitKg = 18_000m },
            new() { Code = "2RM", Description = "Eje doble, un eje rueda doble y otro simple", LimitKg = 16_000m },
            new() { Code = "3RS", Description = "Eje triple (trídem), rueda simple", LimitKg = 19_000m },
            new() { Code = "3RM", Description = "Eje triple, dos ejes rueda doble y uno simple", LimitKg = 23_000m },
            new() { Code = "3RD", Description = "Eje triple (trídem), rueda doble", LimitKg = 25_000m },
            new() { Code = "4RD", Description = "Eje cuádruple, rueda doble", LimitKg = 29_000m },
        ],
        // Algunas clases de la clasificación MOP, leídas de sus diagramas: verificar antes de fiscalizar.
        Rodados =
        [
            new() { Code = "200", Name = "Camión 2 ejes", Groups = "RS RD" },
            new() { Code = "300", Name = "Tracto + semirremolque 1 eje", Groups = "RS RD RD" },
            new() { Code = "310", Name = "Camión 3 ejes", Groups = "RS 2RD" },
            new() { Code = "340", Name = "Camión doble dirección", Groups = "2RS RD" },
            new() { Code = "400", Name = "Camión 2 ejes + remolque 2 ejes", Groups = "RS RD RD RD" },
            new() { Code = "410", Name = "Tracto + semirremolque tándem", Groups = "RS RD 2RD" },
            new() { Code = "690", Name = "Tracto tándem + semirremolque trídem", Groups = "RS 2RD 3RD" },
        ]
    };
}

/// <summary>Límite de un grupo dentro de un rodado, ya resuelto.</summary>
public sealed record AxleGroupLimit(string Code, decimal LimitKg, decimal ToleranceKg, bool Known)
{
    public decimal AllowedKg => LimitKg + ToleranceKg;
}

/// <summary>Peso máximo legal de un rodado: el menor entre la suma de sus grupos y el máximo bruto total.</summary>
public sealed record MopLimit(IReadOnlyList<AxleGroupLimit> Groups, decimal SumOfGroupsKg, decimal LegalMaxKg)
{
    public IEnumerable<string> UnknownCodes => Groups.Where(g => !g.Known).Select(g => g.Code);
    public bool IsComplete => Groups.Count > 0 && Groups.All(g => g.Known);

    /// <summary>Kilos sobre el máximo legal (0 si está dentro de la norma).</summary>
    public decimal ExcessKg(decimal grossKg) => Math.Max(0m, grossKg - LegalMaxKg);
}

/// <summary>Peso medido de un conjunto de ejes (sigla y kilos).</summary>
public sealed record AxleGroupWeight(string Code, decimal Kg);

/// <summary>Peso medido de un conjunto frente a su máximo; <see cref="AllowedKg"/> es null si la sigla no tenía límite.</summary>
public sealed record AxleGroupCheck(string Code, decimal Kg, decimal? AllowedKg)
{
    public decimal ExcessKg => AllowedKg is { } max ? Math.Max(0m, Kg - max) : 0m;
}

public static class MopCalculator
{
    private static readonly char[] Separators = [' ', '-', '+', ',', ';', '/'];

    /// <summary>Separa "RS 2RD 3RD" (también con guiones o comas) en sus siglas, en mayúsculas.</summary>
    public static IReadOnlyList<string> ParseGroups(string? groups)
        => (groups ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(g => g.ToUpperInvariant())
            .ToList();

    /// <summary>
    /// Calcula el máximo legal de un rodado. Las siglas que no están en la tabla de grupos no suman
    /// y dejan el resultado incompleto (<see cref="MopLimit.IsComplete"/> = false).
    /// </summary>
    public static MopLimit Evaluate(MopSettings settings, string? groups)
    {
        var byCode = settings.Groups
            .Where(g => !string.IsNullOrWhiteSpace(g.Code))
            .GroupBy(g => g.Code.Trim().ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First());

        var limits = ParseGroups(groups)
            .Select(code => byCode.TryGetValue(code, out var rule)
                ? new AxleGroupLimit(code, rule.LimitKg, rule.ToleranceKg, true)
                : new AxleGroupLimit(code, 0m, 0m, false))
            .ToList();

        var sum = limits.Sum(l => l.AllowedKg);
        var gross = settings.MaxGrossKg + settings.MaxGrossToleranceKg;
        var legal = settings.MaxGrossKg > 0 ? Math.Min(sum, gross) : sum;
        return new MopLimit(limits, sum, legal);
    }

    public static string FormatKg(decimal kg) => kg.ToString("#,0", CultureInfo.GetCultureInfo("es-CL")) + " kg";

    /// <summary>Nota que la Dirección de Vialidad exige en el certificado de pesaje.</summary>
    public const string CertificateNote =
        "El presente certificado no podrá ser entregado a quien exceda los pesos permitidos que establece el Decreto M.O.P. N° 158, de 1980.";

    /// <summary>"RS:7000 2RD:18000" a partir de los límites del rodado (se guarda en el pesaje).</summary>
    public static string FormatGroupLimits(MopLimit limit)
        => string.Join(" ", limit.Groups.Where(g => g.Known)
            .Select(g => $"{g.Code}:{g.AllowedKg.ToString("0", CultureInfo.InvariantCulture)}"));

    /// <summary>Lee lo que escribe <see cref="FormatGroupLimits"/>; ignora lo que no entiende.</summary>
    public static IReadOnlyList<(string Code, decimal Kg)> ParseGroupLimits(string? text)
        => (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split(':'))
            .Where(p => p.Length == 2 && decimal.TryParse(p[1], NumberStyles.Number, CultureInfo.InvariantCulture, out _))
            .Select(p => (p[0], decimal.Parse(p[1], CultureInfo.InvariantCulture)))
            .ToList();

    /// <summary>"RS:6500 2RD:16900": el peso medido de cada conjunto (se guarda en el pesaje).</summary>
    public static string FormatGroupWeights(IEnumerable<AxleGroupWeight> weights)
        => string.Join(" ", weights.Select(w => $"{w.Code}:{w.Kg.ToString("0.###", CultureInfo.InvariantCulture)}"));

    /// <summary>
    /// Empareja, en orden, el peso medido de cada conjunto con el máximo que tenía al pesar. Los límites guardados
    /// omiten las siglas desconocidas, por eso se comparan las siglas y no solo la posición.
    /// </summary>
    public static IReadOnlyList<AxleGroupCheck> CheckGroups(string? weights, string? limits)
    {
        var max = ParseGroupLimits(limits);
        var next = 0;
        var result = new List<AxleGroupCheck>();
        foreach (var (code, kg) in ParseGroupLimits(weights))
        {
            decimal? allowed = null;
            if (next < max.Count && max[next].Code == code) allowed = max[next++].Kg;
            result.Add(new AxleGroupCheck(code, kg, allowed));
        }
        return result;
    }

    /// <summary>Qué excede el pesaje: "1.230 kg en el total, 2.000 kg en el conjunto 2 (2RD)". Vacío si no excede nada.</summary>
    public static string ExcessText(WeighingRecord r)
    {
        var parts = new List<string>();
        if (r.OverweightKg > 0) parts.Add($"{FormatKg(r.OverweightKg.Value)} en el total");
        parts.AddRange(r.AxleGroupChecks
            .Select((g, i) => (Group: g, Number: i + 1))
            .Where(x => x.Group.ExcessKg > 0)
            .Select(x => $"{FormatKg(x.Group.ExcessKg)} en el conjunto {x.Number} ({x.Group.Code})"));
        return string.Join(", ", parts);
    }

    /// <summary>Líneas del ticket con el control por eje; vacío si el pesaje no se controló.</summary>
    public static IReadOnlyList<string> TicketLines(WeighingRecord r)
    {
        if (r.LegalMaxKg is not { } legal) return [];
        var lines = new List<string> { $"Tipo camión MOP: {$"{r.MopCode} {r.AxleGroups}".Trim()}" };

        var groups = ParseGroupLimits(r.AxleGroupLimits);
        if (groups.Count > 0)
        {
            lines.Add("Máx. por conjunto:");
            lines.AddRange(groups.Select(g => $"  {g.Code,-4} {FormatKg(g.Kg)}"));
        }
        lines.Add($"Máx. peso total: {FormatKg(legal)}");
        var measured = r.AxleGroupChecks;
        if (measured.Count > 0)
        {
            lines.Add("Peso medido por conjunto:");
            foreach (var g in measured)
            {
                lines.Add($"  {g.Code,-4} {FormatKg(g.Kg)}");
                if (g.ExcessKg > 0) lines.Add($"       EXCEDE {FormatKg(g.ExcessKg)}");
            }
            lines.Add("Método: camión detenido, por diferencia entre conjuntos");
        }
        else
        {
            lines.Add("Peso por eje y por conjunto: no medido (báscula de plataforma completa)");
        }
        lines.Add(r.IsOverweight ? $"FUERA DE NORMA: excede {ExcessText(r)}" : "Dentro de norma");
        lines.Add(CertificateNote);
        return lines;
    }

    /// <summary>Datos del generador de carga y de la balanza que pide el certificado (los que existan).</summary>
    public static IReadOnlyList<string> CertificateHeaderLines(WeighingRecord r, string? scaleNumber, string? scaleLocation)
    {
        var lines = new List<string>();
        if (r.Company is { } c)
        {
            if (!string.IsNullOrWhiteSpace(c.RUT)) lines.Add($"RUT:       {c.RUT}");
            if (!string.IsNullOrWhiteSpace(c.Address)) lines.Add($"Dirección: {c.Address}");
        }
        if (!string.IsNullOrWhiteSpace(r.DispatchGuide)) lines.Add($"Guía desp.: {r.DispatchGuide}");
        if (!string.IsNullOrWhiteSpace(scaleNumber)) lines.Add($"Balanza N°: {scaleNumber}");
        if (!string.IsNullOrWhiteSpace(scaleLocation)) lines.Add($"Ubicación: {scaleLocation}");
        return lines;
    }
}
