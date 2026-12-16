using PesaControl.Core.Models;

namespace PesaControl.Data.Services.Erp;

/// <summary>Una línea del documento del ERP: el producto (con su código ERP) y los kilos pesados.</summary>
public sealed record ErpLine(Product? Product, string ProductName, decimal Kg)
{
    public string? ErpCode => Product?.ErpCode?.Trim() is { Length: > 0 } code ? code : null;
}

public static class ErpLines
{
    /// <summary>
    /// Líneas que se envían: una por producto de la carga mixta, o una sola con el neto completo.
    /// Los productos de la carga mixta salen de <see cref="WeighingRecord.LineProducts"/> (la cola los carga).
    /// </summary>
    public static IReadOnlyList<ErpLine> For(WeighingRecord record)
    {
        if (!record.HasProductLines)
            return [new ErpLine(record.Product, record.Product?.Name ?? "", record.NetWeight)];

        return record.ProductLineItems
            .Select(l =>
            {
                Product? product = null;
                if (l.ProductId is { } id) record.LineProducts?.TryGetValue(id, out product);
                if (product is null && l.ProductId == record.ProductId) product = record.Product;
                return new ErpLine(product, product?.Name ?? l.ProductName, l.Kg);
            })
            .ToList();
    }

    /// <summary>"Arena 10000 kg, Ripio 5000 kg" para el comentario del documento.</summary>
    public static string Describe(IReadOnlyList<ErpLine> lines)
        => string.Join(", ", lines.Select(l => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{l.ProductName} {l.Kg:0.###} kg")));
}
