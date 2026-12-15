using System.Drawing.Printing;
using System.Windows.Controls;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Data;
using PesaControl.Data.Repositories;

namespace PesaControl.UI.Services;

/// <summary>Cómo se le habla a la impresora de tickets elegida en Configuración.</summary>
public enum TicketPrinterMode
{
    /// <summary>Texto y comandos ESC/POS en crudo: lo normal en térmicas de 58/80 mm (Epson TM, Bixolon, Xprinter…).</summary>
    EscPos,
    /// <summary>Dibujo con el controlador de Windows: para impresoras láser o de tinta.</summary>
    Windows
}

/// <summary>Resultado de una impresión: si salió el ticket y el mensaje para el operador.</summary>
public sealed record TicketPrintResult(bool Printed, string Message);

public sealed record TicketPrintSettings(string PrinterName, TicketPrinterMode Mode, string ScaleNumber = "", string ScaleLocation = "")
{
    public bool HasPrinter => !string.IsNullOrWhiteSpace(PrinterName);
}

/// <summary>
/// Imprime los tickets en la impresora configurada del puesto. Nunca imprime solo: el operador elige
/// el registro en Registros y pulsa Imprimir ticket. Si no hay impresora configurada,
/// no está instalada o falla, abre el cuadro de impresión de Windows para que el operador elija otra.
/// </summary>
public sealed class TicketPrintService
{
    public const string PrinterNameKey = "ticket_printer_name";
    public const string PrinterModeKey = "ticket_printer_mode";
    // Número correlativo y ubicación de la balanza: los pide el certificado de pesaje del D.S. MOP 158.
    public const string ScaleNumberKey = "ticket_scale_number";
    public const string ScaleLocationKey = "ticket_scale_location";
    private const string HeaderKey = "receiving_company";
    private const string DefaultHeader = AppBrand.NameUpper;

    private readonly DatabaseService? _db;

    public TicketPrintService(DatabaseService? db)
    {
        _db = db;
    }

    public static IReadOnlyList<string> InstalledPrinters()
    {
        try { return PrinterSettings.InstalledPrinters.Cast<string>().OrderBy(n => n).ToList(); }
        catch { return []; }
    }

    public static ITicketPrinter CreatePrinter(string printerName, TicketPrinterMode mode) => mode switch
    {
        TicketPrinterMode.Windows => new WindowsPrinter(printerName),
        _ => new EscPosPrinter(printerName)
    };

    public static string ModeToConfig(TicketPrinterMode mode) => mode == TicketPrinterMode.Windows ? "windows" : "escpos";
    public static TicketPrinterMode ModeFromConfig(string? value) => value == "windows" ? TicketPrinterMode.Windows : TicketPrinterMode.EscPos;

    public async Task<TicketPrintSettings> LoadSettingsAsync()
    {
        var dict = await LoadConfigAsync();
        return ReadSettings(dict);
    }

    private static TicketPrintSettings ReadSettings(IReadOnlyDictionary<string, string> dict) => new(
        PrinterName: dict.GetValueOrDefault(PrinterNameKey, ""),
        Mode: ModeFromConfig(dict.GetValueOrDefault(PrinterModeKey)),
        ScaleNumber: dict.GetValueOrDefault(ScaleNumberKey, ""),
        ScaleLocation: dict.GetValueOrDefault(ScaleLocationKey, ""));

    public async Task SaveSettingsAsync(TicketPrintSettings settings)
    {
        if (_db is null) return;
        using var ctx = _db.CreateContext();
        var repo = new Repository<SystemConfig>(ctx);
        await UpsertAsync(repo, PrinterNameKey, settings.PrinterName.Trim());
        await UpsertAsync(repo, PrinterModeKey, ModeToConfig(settings.Mode));
        await UpsertAsync(repo, ScaleNumberKey, settings.ScaleNumber.Trim());
        await UpsertAsync(repo, ScaleLocationKey, settings.ScaleLocation.Trim());
    }

    /// <summary>Imprime el ticket en la impresora configurada; si no se puede, abre el cuadro de Windows.</summary>
    public async Task<TicketPrintResult> PrintAsync(WeighingRecord record)
    {
        var dict = await LoadConfigAsync();
        return await PrintAsync(record, ReadSettings(dict), HeaderFrom(dict));
    }

    private static async Task<TicketPrintResult> PrintAsync(WeighingRecord record, TicketPrintSettings settings, string header)
    {
        var template = new TicketTemplate { Header = header, ScaleNumber = settings.ScaleNumber, ScaleLocation = settings.ScaleLocation };
        string reason;

        if (!settings.HasPrinter)
        {
            reason = "No hay impresora de tickets configurada";
        }
        else
        {
            var printer = CreatePrinter(settings.PrinterName, settings.Mode);
            bool printed;
            try
            {
                printed = printer.IsAvailable && await printer.PrintAsync(record, template);
            }
            catch
            {
                printed = false;
            }

            if (printed)
                return new(true, $"Ticket {record.TicketNumber} enviado a {settings.PrinterName}");

            reason = $"La impresora {settings.PrinterName} no está disponible";
        }

        // Respaldo: el operador elige la impresora en el cuadro de Windows.
        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true)
            return new(false, $"{reason}. Ticket {record.TicketNumber} sin imprimir.");

        var fallback = new WindowsPrinter(dlg.PrintQueue.Name);
        var ok = await fallback.PrintAsync(record, template);
        return ok
            ? new(true, $"Ticket {record.TicketNumber} enviado a {dlg.PrintQueue.Name}")
            : new(false, $"Error al imprimir el ticket {record.TicketNumber} en {dlg.PrintQueue.Name}");
    }

    private static string HeaderFrom(IReadOnlyDictionary<string, string> dict)
        => dict.GetValueOrDefault(HeaderKey) is { Length: > 0 } header ? header : DefaultHeader;

    private async Task<IReadOnlyDictionary<string, string>> LoadConfigAsync()
    {
        if (_db is null) return new Dictionary<string, string>();
        try
        {
            using var ctx = _db.CreateContext();
            var configs = await new Repository<SystemConfig>(ctx).GetAllAsync();
            return configs
                .GroupBy(c => c.Key)
                .ToDictionary(g => g.Key, g => g.Last().Value);
        }
        catch
        {
            // Sin acceso a la configuración se sigue con los valores por defecto (cuadro de Windows).
            return new Dictionary<string, string>();
        }
    }

    private static async Task UpsertAsync(IRepository<SystemConfig> repo, string key, string value)
    {
        var entry = (await repo.FindAsync(c => c.Key == key)).FirstOrDefault();
        if (entry is not null)
        {
            entry.Value = value;
            await repo.UpdateAsync(entry);
        }
        else
        {
            await repo.AddAsync(new SystemConfig { Key = key, Value = value });
        }
    }
}
