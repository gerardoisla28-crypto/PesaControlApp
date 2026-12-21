namespace PesaControl.Core.Models;

/// <summary>Corrección de la patente de un camión en planta.</summary>
public static class PlateCorrection
{
    public const int MaxPlateLength = 20;
    public const int MaxNotesLength = 500;

    /// <summary>Igual que al registrar la 1ª pesada: sin espacios alrededor y en mayúsculas.</summary>
    public static string Normalize(string? plate) => plate?.Trim().ToUpper() ?? "";

    /// <summary>Agrega la constancia a las notas. Si no cabe, se recorta lo más antiguo.</summary>
    public static string AppendNote(string? notes, string oldPlate, string newPlate, string user, DateTime when)
    {
        var line = $"[{when:dd-MM HH:mm}] Patente corregida de {oldPlate} a {newPlate} por {user}.";
        var text = string.IsNullOrWhiteSpace(notes) ? line : $"{notes.TrimEnd()} {line}";
        return text.Length <= MaxNotesLength ? text : text[^MaxNotesLength..];
    }
}
