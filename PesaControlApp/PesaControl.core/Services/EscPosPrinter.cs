using System.Runtime.InteropServices;
using System.Text;
using PesaControl.Core.Models;

namespace PesaControl.Core.Services;

public class EscPosPrinter : ITicketPrinter
{
    private readonly string _printerName;

    public string Name => $"ESC/POS ({_printerName})";
    public bool IsAvailable
    {
        get
        {
            if (!OpenPrinter(_printerName, out var hPrinter, IntPtr.Zero))
                return false;
            ClosePrinter(hPrinter);
            return true;
        }
    }

    public EscPosPrinter(string printerName = "LPT1")
    {
        _printerName = printerName;
    }

    public async Task<bool> PrintAsync(WeighingRecord record, TicketTemplate? template)
    {
        var data = BuildTicketData(record, template);
        return await Task.Run(() => SendRawData(data));
    }

    public async Task<bool> TestAsync()
    {
        var test = TicketEncoding.GetBytes("\x1B\x40\x1B\x74\x02\x1B\x61\x01PESACONTROL - Prueba de impresión\n\x1B\x64\x04\x1D\x56\x01");
        return await Task.Run(() => SendRawData(test));
    }

    private bool SendRawData(byte[] data)
    {
        if (!OpenPrinter(_printerName, out var hPrinter, IntPtr.Zero))
            return false;

        try
        {
            var docInfo = new DOC_INFO_1
            {
                pDocName = "PesaControl Ticket",
                pOutputFile = null,
                pDatatype = "RAW"
            };

            if (!StartDocPrinter(hPrinter, 1, ref docInfo))
                return false;

            if (!StartPagePrinter(hPrinter))
            {
                EndDocPrinter(hPrinter);
                return false;
            }

            var pBytes = Marshal.AllocHGlobal(data.Length);
            try
            {
                Marshal.Copy(data, 0, pBytes, data.Length);
                if (!WritePrinter(hPrinter, pBytes, data.Length, out var written))
                    return false;
                return written == data.Length;
            }
            finally
            {
                Marshal.FreeHGlobal(pBytes);
                EndPagePrinter(hPrinter);
                EndDocPrinter(hPrinter);
            }
        }
        finally
        {
            ClosePrinter(hPrinter);
        }
    }

    // Las térmicas ESC/POS no entienden Unicode: el texto se envía en la página de códigos PC850
    // (ESC t 2), que incluye ñ, tildes y ° y es la que traen por defecto casi todas las Epson y compatibles.
    private static readonly Encoding TicketEncoding = CreateTicketEncoding();

    private static Encoding CreateTicketEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(850, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
    }

    internal static byte[] BuildTicketData(WeighingRecord record, TicketTemplate? template)
    {
        var sb = new StringBuilder();

        sb.Append("\x1B\x40");        // inicializar
        sb.Append("\x1B\x74\x02");    // página de códigos PC850

        sb.Append("\x1B\x61\x01");
        sb.Append("\x1B\x45\x01");
        sb.AppendLine(template?.Header is { Length: > 0 } header ? header : PesaControl.Core.Models.AppBrand.NameUpper);
        sb.Append("\x1B\x45\x00");
        sb.AppendLine(new string('=', 32));

        if (record.WeighingType == PesaControl.Core.Models.WeighingType.Test)
        {
            sb.Append("\x1B\x45\x01");
            sb.AppendLine("*** PRUEBA - SIN VALOR ***");
            sb.Append("\x1B\x45\x00");
        }
        if (record.Status == PesaControl.Core.Models.WeighingStatus.Cancelled)
        {
            sb.Append("\x1B\x45\x01");
            sb.AppendLine("*** ANULADO - SIN VALOR ***");
            sb.Append("\x1B\x45\x00");
            sb.AppendLine(record.CancellationText);
        }

        sb.Append("\x1B\x61\x00");
        sb.AppendLine($"Ticket:    {record.TicketNumber}");
        sb.AppendLine($"Tipo:      {record.WeighingTypeText}");
        if (record.IsSinglePass)
            sb.AppendLine($"Fecha:     {record.WeighInTime:dd/MM/yyyy HH:mm}");
        else
        {
            sb.AppendLine($"1a pesada: {record.WeighInTime:dd/MM/yyyy HH:mm}");
            if (record.WeighOutTime is { } salida)
                sb.AppendLine($"2a pesada: {salida:dd/MM/yyyy HH:mm}");
        }
        sb.AppendLine($"Patente:   {record.LicensePlate}");
        sb.AppendLine($"País:      {record.PlateCountry}");
        sb.AppendLine($"Operador:  {record.OperatorName}");
        sb.AppendLine($"Conductor: {record.DriverName}");
        sb.AppendLine($"Producto:  {(record.HasProductLines ? "carga mixta (ver detalle)" : record.Product?.Name ?? "-")}");
        sb.AppendLine($"Empresa:   {record.Company?.Name ?? "-"}");
        foreach (var line in PesaControl.Core.Models.MopCalculator.CertificateHeaderLines(record, template?.ScaleNumber, template?.ScaleLocation))
            sb.AppendLine(line);
        sb.AppendLine(new string('-', 32));

        sb.Append("\x1B\x61\x01");
        sb.AppendLine("PESOS");
        sb.Append("\x1B\x61\x00");
        if (!record.IsSinglePass)
        {
            sb.AppendLine($"Bruto:        {record.GrossWeightText,10} kg");
            sb.AppendLine($"Tara:         {record.TareWeightText,10} kg");
        }
        sb.Append("\x1B\x45\x01");
        sb.AppendLine(record.IsSinglePass
            ? $"Peso:         {record.NetWeightText,10} kg"
            : $"Neto:         {record.NetWeightText,10} kg");
        sb.Append("\x1B\x45\x00");
        foreach (var line in PesaControl.Core.Models.MopCalculator.TicketLines(record))
            sb.AppendLine(line);
        foreach (var line in PesaControl.Core.Models.ProductLines.TicketLines(record))
            sb.AppendLine(line);
        var observations = PesaControl.Core.Models.WeighingObservations.TicketLines(record, 32);
        if (observations.Count > 0)
        {
            sb.AppendLine(new string('-', 32));
            foreach (var line in observations)
                sb.AppendLine(line);
        }
        sb.AppendLine(new string('=', 32));

        sb.Append("\x1B\x61\x01");
        sb.AppendLine(template?.Footer is { Length: > 0 } footer ? footer : "Gracias por su preferencia");

        // Avanza el papel antes del corte: sin esto la cuchilla corta encima del pie del ticket.
        sb.Append("\x1B\x64\x04");
        sb.Append("\x1D\x56\x01");

        return TicketEncoding.GetBytes(sb.ToString().Replace("\r\n", "\n"));
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool StartDocPrinter(IntPtr hPrinter, int level, ref DOC_INFO_1 pDocInfo);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr hPrinter, IntPtr pBytes, int dwCount, out int dwWritten);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOC_INFO_1
    {
        public string pDocName;
        public string? pOutputFile;
        public string pDatatype;
    }
}
