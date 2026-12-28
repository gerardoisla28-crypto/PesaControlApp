using PesaControl.Core.Models;

namespace PesaControl.Core.Services;

/// <summary>
/// Peso por conjunto de ejes con el camión detenido, en una báscula de plataforma completa: el camión sube un
/// conjunto, se detiene, se toma el peso total y se resta la lectura anterior. Solo necesita el peso total, así
/// que sirve con cualquier visor. No conoce la báscula: quien lo usa le entrega pesos ya estables.
/// </summary>
public sealed class StaticAxleWeighing
{
    /// <summary>Lo mínimo que debe subir el peso para aceptar que subió otro conjunto.</summary>
    public const decimal MinGroupKg = 200m;

    /// <summary>
    /// Diferencia máxima entre la última lectura por ejes y la pesada que se registra. Más que esto indica que
    /// el camión se movió o que cambió la carga, y los pesos por conjunto ya no corresponden.
    /// </summary>
    public const decimal TotalToleranceKg = 60m;

    private readonly List<decimal> _readings = [];

    /// <summary>Siglas de los conjuntos, de adelante hacia atrás.</summary>
    public IReadOnlyList<string> Groups { get; }

    /// <summary>Peso total de la báscula al detenerse con cada conjunto arriba.</summary>
    public IReadOnlyList<decimal> Readings => _readings;

    public StaticAxleWeighing(IEnumerable<string> groups) => Groups = groups.ToList();

    public bool IsStarted => _readings.Count > 0;
    public bool IsComplete => Groups.Count > 0 && _readings.Count == Groups.Count;

    /// <summary>Conjunto que toca pesar (desde 0); null si ya están todos.</summary>
    public int? NextIndex => _readings.Count < Groups.Count ? _readings.Count : null;

    /// <summary>Kilos del conjunto, o null si todavía no se pesa.</summary>
    public decimal? GroupKg(int index)
        => index < 0 || index >= _readings.Count ? null
            : index == 0 ? _readings[0] : _readings[index] - _readings[index - 1];

    /// <summary>Anota el peso total estable con el conjunto que tocaba arriba. Devuelve el motivo si no se acepta.</summary>
    public string? Capture(decimal stableTotalKg)
    {
        if (NextIndex is not { } index)
            return "Ya se pesaron todos los conjuntos de este camión.";

        var previous = index == 0 ? 0m : _readings[index - 1];
        var increase = stableTotalKg - previous;
        if (increase < -TotalToleranceKg)
            return $"El peso bajó de {MopCalculator.FormatKg(previous)} a {MopCalculator.FormatKg(stableTotalKg)}: "
                 + "parte del camión salió de la báscula. Quite los pesos por eje y empiece de nuevo.";
        if (increase < MinGroupKg)
            return index == 0
                ? $"No hay ejes sobre la báscula. Haga subir el conjunto 1 ({Groups[0]}) y detenga el camión."
                : $"El peso casi no cambió desde el conjunto anterior. Haga subir el conjunto {index + 1} ({Groups[index]}) y detenga el camión.";

        _readings.Add(stableTotalKg);
        return null;
    }

    /// <summary>Quita la última lectura, por si se tomó antes de que subiera el conjunto completo.</summary>
    public void UndoLast()
    {
        if (_readings.Count > 0) _readings.RemoveAt(_readings.Count - 1);
    }

    public void Clear() => _readings.Clear();

    /// <summary>
    /// El camión que se estaba pesando se fue: la báscula marca menos de la mitad del primer conjunto.
    /// Las lecturas no deben usarse con el camión siguiente.
    /// </summary>
    public bool HasTruckLeft(decimal currentKg) => IsStarted && currentKg < _readings[0] / 2m;

    /// <summary>
    /// Cierra el pesaje por ejes con el peso total de la pesada. El último conjunto absorbe la pequeña diferencia
    /// con su lectura, para que los conjuntos sumen exactamente el total. Si no cuadra, devuelve el motivo.
    /// </summary>
    public string? Finish(decimal totalKg, out IReadOnlyList<AxleGroupWeight> weights)
    {
        weights = [];
        if (!IsComplete)
            return $"faltan {Groups.Count - _readings.Count} de {Groups.Count} conjuntos por pesar. "
                 + "Tome los que faltan o quite los pesos por eje.";

        var difference = Math.Abs(totalKg - _readings[^1]);
        if (difference > TotalToleranceKg)
            return $"el peso cambió {MopCalculator.FormatKg(difference)} desde el último conjunto. "
                 + "Repita el último conjunto o quite los pesos por eje.";

        var result = new List<AxleGroupWeight>();
        for (var i = 0; i < Groups.Count; i++)
        {
            var before = i == 0 ? 0m : _readings[i - 1];
            var after = i == Groups.Count - 1 ? totalKg : _readings[i];
            result.Add(new AxleGroupWeight(Groups[i], after - before));
        }
        weights = result;
        return null;
    }
}
