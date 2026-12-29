using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PesaControl.Core.Models;
using PesaControl.Data.Data;
using PesaControl.UI.Services;
using PesaControl.UI.Views;

namespace PesaControl.UI.Views;

public partial class RegistroDetailPopup : Window
{
    public string TicketInfo { get; }
    public string TicketNumber { get; }
    public string LicensePlate { get; }
    public string ProductName { get; }
    public string CompanyName { get; }
    public string OperatorName { get; }
    public string DriverName { get; }
    public string GrossWeight { get; }
    public string TareWeight { get; }
    public string NetWeight { get; }
    public string EntryDate { get; }
    public string ExitDate { get; }
    public string Notes { get; }
    public string MopDetail { get; }
    public string DispatchGuide { get; }
    public bool HasSapData { get; }
    public string SapDetail { get; }
    public bool IsCancelled { get; }
    public string CancellationDetail { get; }
    public string StatusText { get; }
    public Brush StatusColor { get; }
    public WeighingRecord Record { get; }
    public bool HasPhotos => PhotoStorage.HasAny(Record.PhotoPath) || PhotoStorage.HasAny(Record.PhotoPathExit);

    private readonly TicketPrintService _ticketPrinter;

    public RegistroDetailPopup(WeighingRecord record, TicketPrintService? ticketPrinter = null)
    {
        Record = record;
        _ticketPrinter = ticketPrinter ?? new TicketPrintService(null);
        TicketInfo = $"Ticket: {record.TicketNumber} · {record.WeighingTypeText}";
        TicketNumber = record.TicketNumber;
        LicensePlate = record.LicensePlate;
        // Carga mixta: un producto por renglón con sus kilos.
        ProductName = record.HasProductLines
            ? string.Join(Environment.NewLine, record.ProductLineItems.Select(l => $"{l.ProductName}: {WeightFormat.FormatKg(l.Kg, record.WeightDecimals)}{(l.IsMeasured ? " (pesado por etapa)" : "")}"))
            : record.Product?.Name ?? "-";
        CompanyName = record.Company?.Name ?? "-";
        OperatorName = string.IsNullOrWhiteSpace(record.OperatorName) ? "-" : record.OperatorName;
        DriverName = string.IsNullOrWhiteSpace(record.DriverName) ? "-" : record.DriverName;
        GrossWeight = record.GrossKg is null ? "—" : $"{record.GrossWeightText} kg";
        TareWeight = record.TareKg is null ? "—" : $"{record.TareWeightText} kg";
        NetWeight = record.NetWeightText;
        EntryDate = record.WeighInTime.ToString("dd/MM/yyyy HH:mm");
        ExitDate = record.IsSinglePass ? "Pesada única" : record.WeighOutTime?.ToString("dd/MM/yyyy HH:mm") ?? "Pendiente";
        Notes = string.IsNullOrWhiteSpace(record.Notes) ? "Sin observaciones" : record.Notes;
        MopDetail = record.LegalMaxKg is { } legal
            ? $"{$"{record.MopCode} {record.AxleGroups}".Trim()} · máximo legal {MopCalculator.FormatKg(legal)} · "
              + (record.IsOverweight ? $"FUERA DE NORMA, excede {MopCalculator.ExcessText(record)}" : "dentro de norma")
              + (record.AxleGroupChecks.Count == 0 ? ""
                  : Environment.NewLine + "Medido: " + string.Join(" · ", record.AxleGroupChecks.Select(g => $"{g.Code} {MopCalculator.FormatKg(g.Kg)}")))
            : "No se controló";
        DispatchGuide = string.IsNullOrWhiteSpace(record.DispatchGuide) ? "—" : record.DispatchGuide;
        HasSapData = record.MovementType != MovementType.None || !string.IsNullOrWhiteSpace(record.ErpDocumentRef);
        SapDetail = (record.MovementType switch
        {
            MovementType.Receipt => "Recepción",
            MovementType.Dispatch => "Despacho",
            _ => "Sin tipo de movimiento"
        }) + (string.IsNullOrWhiteSpace(record.ErpDocumentRef) ? "" : $" · documento {record.ErpDocumentRef}");

        IsCancelled = record.Status == WeighingStatus.Cancelled;
        CancellationDetail = record.CancellationText;

        StatusText = record.Status switch
        {
            WeighingStatus.WeighingIn => "Pesando entrada",
            WeighingStatus.WeighingOut => "Pesando salida",
            WeighingStatus.Completed => "Completado",
            WeighingStatus.Cancelled => "Anulado",
            _ => record.Status.ToString()
        };

        StatusColor = record.Status switch
        {
            WeighingStatus.Completed => new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50)),
            WeighingStatus.WeighingIn => new SolidColorBrush(Color.FromRgb(0xFF, 0x98, 0x00)),
            WeighingStatus.WeighingOut => new SolidColorBrush(Color.FromRgb(0x21, 0x96, 0xF3)),
            WeighingStatus.Cancelled => new SolidColorBrush(Color.FromRgb(0xF4, 0x43, 0x36)),
            _ => new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA))
        };

        InitializeComponent();
        DataContext = this;
    }

    private async void PrintTicket_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var result = await _ticketPrinter.PrintAsync(Record);
            if (!result.Printed)
                MessageBox.Show(this, result.Message, "Imprimir ticket", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"No se pudo imprimir: {ex.Message}", "Imprimir ticket", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ShowPhotos_Click(object sender, RoutedEventArgs e)
    {
        var fotoPopup = new FotoPopup(Record);
        fotoPopup.Owner = this;
        fotoPopup.ShowDialog();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
