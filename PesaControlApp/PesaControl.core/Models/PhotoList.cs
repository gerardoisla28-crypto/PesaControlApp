namespace PesaControl.Core.Models;

/// <summary>
/// Un pesaje puede tener varias fotos por etapa (la cámara y cada canal del DVR). Se guardan en
/// <see cref="WeighingRecord.PhotoPath"/> (entrada) y <see cref="WeighingRecord.PhotoPathExit"/> (salida)
/// como una lista separada por punto y coma, sin cambiar el esquema. Un valor antiguo con una sola ruta
/// sigue siendo una lista válida de un elemento.
/// </summary>
public static class PhotoList
{
    public const char Separator = ';';

    public static IReadOnlyList<string> Split(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Une las rutas; devuelve null si no queda ninguna, para que la columna quede vacía.</summary>
    public static string? Join(IEnumerable<string> paths)
    {
        var list = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return list.Count == 0 ? null : string.Join(Separator, list);
    }
}
