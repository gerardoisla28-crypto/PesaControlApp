namespace PesaControl.Core.Models;

/// <summary>Tiempo que lleva un camión en planta, desde su 1ª pesada.</summary>
public static class InPlantTime
{
    /// <summary>Desde aquí se resalta: lo normal es que el camión ya hubiera salido.</summary>
    public static readonly TimeSpan LongStay = TimeSpan.FromHours(12);

    public static bool IsLong(DateTime since, DateTime now) => now - since >= LongStay;

    public static string Format(DateTime since, DateTime now)
    {
        var elapsed = now - since;
        if (elapsed < TimeSpan.FromMinutes(1)) return "recién entró";
        if (elapsed < TimeSpan.FromHours(1)) return $"{elapsed.Minutes} min";
        if (elapsed < TimeSpan.FromDays(1)) return $"{elapsed.Hours} h {elapsed.Minutes:D2} min";
        var days = (int)elapsed.TotalDays;
        return $"{days} {(days == 1 ? "día" : "días")} {elapsed.Hours} h";
    }
}
