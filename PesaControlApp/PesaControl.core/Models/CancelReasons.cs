namespace PesaControl.Core.Models;

/// <summary>Motivos habituales para anular un pesaje y cómo se arma el texto que se guarda.</summary>
public static class CancelReasons
{
    public const int MaxLength = 200;
    public const string Other = "Otro motivo";

    public static readonly string[] All =
    [
        "El camión se retiró sin completar el pesaje",
        "Error en los datos del pesaje",
        "Pesaje duplicado",
        "Problema con la báscula",
        Other
    ];

    /// <summary>
    /// Une el motivo elegido con el detalle escrito. Devuelve null si falta información:
    /// no se eligió motivo, o es «Otro motivo» y no se explicó cuál.
    /// </summary>
    public static string? Compose(string? reason, string? detail)
    {
        var text = detail?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(reason)) return null;
        if (reason == Other) return text.Length == 0 ? null : Limit(text);
        return Limit(text.Length == 0 ? reason : $"{reason}: {text}");
    }

    private static string Limit(string text) => text.Length <= MaxLength ? text : text[..MaxLength];
}
