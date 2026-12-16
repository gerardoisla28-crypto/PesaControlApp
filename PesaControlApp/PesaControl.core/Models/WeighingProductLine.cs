using System.Text.Json;
using System.Text.Json.Serialization;

namespace PesaControl.Core.Models;

/// <summary>
/// Una línea de una carga mixta (módulo «Varios productos por pesaje»): qué producto y cuántos kilos.
/// El nombre se guarda tal como estaba al pesar, para que el ticket no cambie si después se renombra el producto.
/// </summary>
public sealed class WeighingProductLine
{
    [JsonPropertyName("p")] public int? ProductId { get; set; }
    [JsonPropertyName("n")] public string ProductName { get; set; } = "";
    [JsonPropertyName("kg")] public decimal Kg { get; set; }
}

/// <summary>Resultado de repartir el neto entre las líneas: las líneas con sus kilos finales, o el motivo del error.</summary>
public sealed record ProductSplit(IReadOnlyList<WeighingProductLine> Lines, string? Error)
{
    public bool IsValid => Error is null;
}

/// <summary>
/// Reglas de la carga mixta. El operador escribe los kilos de cada producto salvo el último, que se lleva
/// el resto del neto: así la suma de las líneas siempre es igual al neto medido por la báscula.
/// </summary>
public static class ProductLines
{
    /// <summary>Máximo de líneas por pesaje (lo que cabe en un ticket de 80 mm sin cortar).</summary>
    public const int MaxLines = 10;

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string? Serialize(IReadOnlyCollection<WeighingProductLine>? lines)
        => lines is null || lines.Count == 0 ? null : JsonSerializer.Serialize(lines, Json);

    public static List<WeighingProductLine> Parse(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<WeighingProductLine>>(stored, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Revisa las líneas antes de la 1ª pesada (aún no hay neto): al menos dos, todas con producto,
    /// y kilos mayores que cero en todas menos la última.
    /// </summary>
    public static string? Validate(IReadOnlyList<WeighingProductLine> lines)
    {
        if (lines.Count < 2) return "Una carga mixta necesita al menos dos productos.";
        if (lines.Count > MaxLines) return $"Una carga mixta admite hasta {MaxLines} productos.";
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].ProductId is null && string.IsNullOrWhiteSpace(lines[i].ProductName))
                return $"Elija el producto de la línea {i + 1}.";
            if (i < lines.Count - 1 && lines[i].Kg <= 0)
                return $"Escriba los kilos de {Name(lines[i], i)} (la última línea se calcula sola).";
        }
        var repeated = lines.Where(l => l.ProductId is not null).GroupBy(l => l.ProductId).FirstOrDefault(g => g.Count() > 1);
        if (repeated is not null)
            return $"El producto {repeated.First().ProductName} está repetido: júntelo en una sola línea.";
        return null;
    }

    /// <summary>
    /// Reparte el neto: las líneas conservan sus kilos y la última recibe lo que falta. Error si las primeras
    /// ya suman el neto o más (la última quedaría en cero o negativa).
    /// </summary>
    public static ProductSplit Distribute(IReadOnlyList<WeighingProductLine> lines, decimal netKg, int decimals)
    {
        if (Validate(lines) is { } error) return new([], error);

        var declared = lines.Take(lines.Count - 1).Sum(l => l.Kg);
        var rest = netKg - declared;
        if (rest <= 0)
            return new([], $"Los productos escritos suman {WeightFormat.FormatKg(declared, decimals)} y el neto es "
                           + $"{WeightFormat.FormatKg(netKg, decimals)}: no queda nada para {Name(lines[^1], lines.Count - 1)}. Corrija los kilos.");

        var result = lines.Select(l => new WeighingProductLine { ProductId = l.ProductId, ProductName = l.ProductName, Kg = l.Kg }).ToList();
        result[^1].Kg = rest;
        return new(result, null);
    }

    /// <summary>"Arena 10.000 kg + Ripio 5.000 kg" para listas y exportaciones.</summary>
    public static string Summary(IReadOnlyList<WeighingProductLine> lines, int decimals)
        => string.Join(" + ", lines.Select(l => $"{l.ProductName} {WeightFormat.FormatKg(l.Kg, decimals)}"));

    /// <summary>Detalle para el ticket de 32 columnas: un producto por línea con sus kilos alineados a la derecha.</summary>
    public static IEnumerable<string> TicketLines(WeighingRecord record)
    {
        var lines = record.ProductLineItems;
        if (lines.Count == 0) yield break;
        yield return "Detalle de la carga:";
        foreach (var l in lines)
        {
            var kg = WeightFormat.Format(l.Kg, record.WeightDecimals) + " kg";
            var name = l.ProductName.Length > 31 - kg.Length - 1 ? l.ProductName[..Math.Max(1, 31 - kg.Length - 1)] : l.ProductName;
            yield return " " + name.PadRight(31 - kg.Length) + kg;
        }
    }

    private static string Name(WeighingProductLine line, int index)
        => string.IsNullOrWhiteSpace(line.ProductName) ? $"la línea {index + 1}" : line.ProductName;
}
