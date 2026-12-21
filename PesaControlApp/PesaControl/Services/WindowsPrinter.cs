using System.Drawing;
using System.Drawing.Printing;
using System.Text;
using PesaControl.Core.Models;
using PesaControl.Core.Services;

namespace PesaControl.UI.Services;

public class WindowsPrinter : ITicketPrinter
{
    private readonly string _printerName;

    public string Name => $"Windows ({_printerName})";
    public bool IsAvailable => PrinterSettings.InstalledPrinters.Cast<string>().Contains(_printerName);

    public WindowsPrinter(string printerName)
    {
        _printerName = printerName;
    }

    public Task<bool> PrintAsync(WeighingRecord record, TicketTemplate? template)
    {
        try
        {
            var doc = new PrintDocument
            {
                PrinterSettings = new PrinterSettings { PrinterName = _printerName },
                DocumentName = $"Ticket-{record.TicketNumber}"
            };

            var content = BuildTicketText(record, template);
            doc.PrintPage += (s, e) =>
            {
                var font = new Font("Courier New", 10);
                var y = e.MarginBounds.Top;
                foreach (var line in content.Split('\n'))
                {
                    e.Graphics?.DrawString(line.TrimEnd('\r'), font, Brushes.Black, e.MarginBounds.Left, y);
                    y += font.Height + 2;
                }
                e.HasMorePages = false;
            };

            doc.Print();
            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public Task<bool> TestAsync()
    {
        try
        {
            var doc = new PrintDocument
            {
                PrinterSettings = new PrinterSettings { PrinterName = _printerName },
                DocumentName = $"{AppBrand.Name} Test"
            };

            doc.PrintPage += (s, e) =>
            {
                var font = new Font("Courier New", 12);
                e.Graphics?.DrawString($"{AppBrand.NameUpper} - Test de impresión", font, Brushes.Black, 10, 10);
                e.HasMorePages = false;
            };

            doc.Print();
            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    private static string BuildTicketText(WeighingRecord record, TicketTemplate? template)
    {
        var sb = new StringBuilder();
        sb.AppendLine(template?.Header ?? AppBrand.NameUpper);
        sb.AppendLine(new string('=', 40));
        if (record.WeighingType == WeighingType.Test)
            sb.AppendLine("*** PRUEBA DE BÁSCULA - SIN VALOR ***");
        if (record.Status == WeighingStatus.Cancelled)
        {
            sb.AppendLine("*** ANULADO - SIN VALOR ***");
            sb.AppendLine(record.CancellationText);
        }
        sb.AppendLine($"Ticket:    {record.TicketNumber}");
        sb.AppendLine($"Tipo:      {record.WeighingTypeText}");
        sb.AppendLine($"Fecha:     {record.WeighInTime:dd/MM/yyyy HH:mm}");
        sb.AppendLine($"Patente:   {record.LicensePlate}");
        sb.AppendLine($"País:      {record.PlateCountry}");
        sb.AppendLine($"Operador:  {record.OperatorName}");
        sb.AppendLine($"Conductor: {record.DriverName}");
        sb.AppendLine($"Producto:  {(record.HasProductLines ? "carga mixta (ver detalle)" : record.Product?.Name ?? "-")}");
        sb.AppendLine($"Empresa:   {record.Company?.Name ?? "-"}");
        foreach (var line in PesaControl.Core.Models.MopCalculator.CertificateHeaderLines(record, template?.ScaleNumber, template?.ScaleLocation))
            sb.AppendLine(line);
        sb.AppendLine(new string('-', 40));
        if (record.IsSinglePass)
            sb.AppendLine($"Peso:         {record.NetWeightText,10} kg");
        else
        {
            sb.AppendLine($"Bruto:        {record.GrossWeightText,10} kg");
            sb.AppendLine($"Tara:         {record.TareWeightText,10} kg");
            sb.AppendLine($"Neto:         {record.NetWeightText,10} kg");
        }
        foreach (var line in PesaControl.Core.Models.MopCalculator.TicketLines(record))
            sb.AppendLine(line);
        foreach (var line in PesaControl.Core.Models.ProductLines.TicketLines(record))
            sb.AppendLine(line);
        var observations = WeighingObservations.TicketLines(record, 40);
        if (observations.Count > 0)
        {
            sb.AppendLine(new string('-', 40));
            foreach (var line in observations)
                sb.AppendLine(line);
        }
        sb.AppendLine(new string('=', 40));
        sb.AppendLine(template?.Footer ?? "Gracias por su preferencia");
        return sb.ToString();
    }
}
