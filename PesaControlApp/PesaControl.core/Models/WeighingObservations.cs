namespace PesaControl.Core.Models;

/// <summary>
/// Observaciones del pesaje: texto libre que escribe el operador en Pesaje, se guarda en
/// <see cref="WeighingRecord.Notes"/> y se imprime en el ticket.
/// </summary>
public static class WeighingObservations
{
    /// <summary>Largo de la columna Notes en la base de datos.</summary>
    public const int MaxLength = 500;

    /// <summary>Sin espacios ni saltos de línea sobrantes; null si quedó vacío. Se recorta al largo máximo.</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var clean = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length <= MaxLength ? clean : clean[..MaxLength];
    }

    /// <summary>
    /// Une lo ya guardado con lo que se escribió en la 2ª pesada sin perder nada:
    /// si uno contiene al otro queda el más completo; si no, se agrega al final.
    /// </summary>
    public static string Merge(string? existing, string? typed)
    {
        var old = Normalize(existing);
        var now = Normalize(typed);
        if (now is null) return old ?? "";
        if (old is null || now.Contains(old, StringComparison.Ordinal)) return now;
        if (old.Contains(now, StringComparison.Ordinal)) return old;
        var joined = $"{old} {now}";
        return joined.Length <= MaxLength ? joined : joined[..MaxLength];
    }

    /// <summary>
    /// Renglones del ticket: «Observaciones:» y el texto cortado por palabras al ancho del papel.
    /// Vacío si el pesaje no tiene observaciones.
    /// </summary>
    public static IReadOnlyList<string> TicketLines(WeighingRecord record, int width)
    {
        var text = Normalize(record.Notes);
        if (text is null) return [];

        var lines = new List<string> { "Observaciones:" };
        var current = "";
        foreach (var word in text.Split(' '))
        {
            var rest = word;
            // Una palabra más larga que el renglón (p. ej. un código) se parte.
            while (rest.Length > width)
            {
                if (current.Length > 0) { lines.Add(current); current = ""; }
                lines.Add(rest[..width]);
                rest = rest[width..];
            }
            if (rest.Length == 0) continue;
            if (current.Length == 0) current = rest;
            else if (current.Length + 1 + rest.Length <= width) current += " " + rest;
            else { lines.Add(current); current = rest; }
        }
        if (current.Length > 0) lines.Add(current);
        return lines;
    }
}
