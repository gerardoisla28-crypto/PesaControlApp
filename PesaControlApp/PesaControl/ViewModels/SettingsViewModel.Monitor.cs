using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Models;
using PesaControl.Core.Services;

namespace PesaControl.UI.ViewModels;

/// <summary>
/// Lectura en vivo de la báscula que se está editando: peso interpretado, estado y la trama cruda
/// (texto y hexadecimal) tal como llega del visor. Sirve para la puesta en marcha con un visor nuevo.
/// Mientras está abierta, las básculas conectadas sueltan su puerto y se reconectan al cerrarla.
/// </summary>
public partial class SettingsViewModel
{
    private const int MonitorMaxLines = 400;

    private readonly object _monitorGate = new();
    private readonly LinkedList<string> _monitorLines = new();
    private CancellationTokenSource? _monitorCts;
    private WeighingService? _monitorService;
    private IWeighingProtocol? _monitorProtocol;
    private List<ScaleInstance> _monitorReleased = [];
    private bool _monitorRefreshQueued;

    [ObservableProperty] private bool _isMonitoring;
    [ObservableProperty] private bool _isMonitorPaused;
    [ObservableProperty] private bool _monitorShowHex = true;
    [ObservableProperty] private string _monitorText = "Pulse «Iniciar lectura en vivo» para ver lo que envía el visor.";
    [ObservableProperty] private string _monitorWeightText = "—";
    [ObservableProperty] private string _monitorStateText = "Sin datos";
    [ObservableProperty] private string _monitorStateKind = "None"; // None, Stable, Unstable, Error

    // ── Puertos ──────────────────────────────────────────

    [RelayCommand]
    private void RefreshPorts()
    {
        OnPropertyChanged(nameof(AvailablePorts));
        var ports = AvailablePorts;
        ScaleStatusMessage = ports.Length == 0
            ? "No se encontró ningún puerto COM. Revise el cable USB y el controlador del adaptador."
            : $"Puertos disponibles: {string.Join(", ", ports)}.";
    }

    // ── Lectura en vivo ──────────────────────────────────

    [RelayCommand]
    private async Task StartMonitorAsync()
    {
        if (EditingScale is null) return;
        await StopMonitorAsync();

        lock (_monitorGate) _monitorLines.Clear();
        MonitorWeightText = "—";
        SetMonitorState("None", "Conectando…");
        IsMonitorPaused = false;

        var scale = EditingScale;
        var config = scale.ToCommunicationConfig();
        var where = ProtocolCatalog.IsTcp(scale.ProtocolType) ? $"{config.IpAddress}:{config.TcpPort}" : config.PortName;

        _monitorReleased = await ReleaseConnectedScalesAsync();

        try
        {
            var protocol = ScaleManager.CreateProtocol(scale);
            var service = new WeighingService(protocol, config);
            _monitorProtocol = protocol;
            _monitorService = service;

            if (protocol is IRawTrafficSource raw)
                raw.RawTraffic += OnMonitorTraffic;
            else
                AppendMonitorLine("Este protocolo no muestra la trama cruda: solo se verá el peso interpretado. " +
                                  "Para ver los bytes, use el protocolo «ASCII serie/USB (configurable)» o «Modbus RTU (configurable)».");

            service.WeightUpdated += (_, _) => OnMonitorReading();
            service.StabilityChanged += (_, _) => OnMonitorReading();
            service.ErrorOccurred += (_, e) => AppendMonitorLine($"⚠ {e}");

            AppendMonitorLine($"Abriendo {where} con {protocol.Name}…");
            await service.ConnectAsync();

            if (!protocol.IsConnected)
            {
                AppendMonitorLine($"No se pudo abrir {where}. Verifique que exista y que ningún otro programa lo use.");
                SetMonitorState("Error", "Sin conexión");
                await StopMonitorAsync();
                return;
            }

            AppendMonitorLine($"Conectado a {where}. Estabilidad: ±{scale.StabilityToleranceKg:0.###} kg durante {scale.StabilitySeconds:0.#} s.");
            SetMonitorState("None", "Esperando datos…");
            IsMonitoring = true;

            var cts = new CancellationTokenSource();
            _monitorCts = cts;
            if (!ProtocolCatalog.IsEventDriven(scale.ProtocolType))
                _ = PollMonitorAsync(service, Math.Max(scale.ReadIntervalMs, 200), cts.Token);
            _ = WatchSilenceAsync(service, cts.Token);
        }
        catch (Exception ex)
        {
            AppendMonitorLine($"Error al abrir la lectura en vivo: {ex.Message}");
            SetMonitorState("Error", "Error");
            AppLog.Error("Báscula", "Lectura en vivo", ex);
            await StopMonitorAsync();
        }
    }

    [RelayCommand]
    public async Task StopMonitorAsync()
    {
        _monitorCts?.Cancel();
        _monitorCts = null;

        var protocol = _monitorProtocol;
        var service = _monitorService;
        _monitorProtocol = null;
        _monitorService = null;

        if (protocol is IRawTrafficSource raw)
            raw.RawTraffic -= OnMonitorTraffic;

        if (service is not null)
        {
            try { await service.DisconnectAsync(); }
            catch (Exception ex) { AppLog.Warning("Báscula", $"Al cerrar la lectura en vivo: {ex.Message}"); }
        }
        (protocol as IDisposable)?.Dispose();

        if (IsMonitoring) AppendMonitorLine("Lectura detenida.");
        IsMonitoring = false;

        var released = _monitorReleased;
        _monitorReleased = [];
        if (released.Count > 0) await ReconnectScalesAsync(released);
    }

    [RelayCommand]
    private void ClearMonitor()
    {
        lock (_monitorGate) _monitorLines.Clear();
        MonitorText = "";
    }

    [RelayCommand]
    private void CopyMonitor()
    {
        string text;
        lock (_monitorGate) text = string.Join(Environment.NewLine, _monitorLines);
        try
        {
            Clipboard.SetText(text);
            ScaleStatusMessage = "Trama copiada al portapapeles.";
        }
        catch (Exception ex)
        {
            ScaleStatusMessage = $"No se pudo copiar: {ex.Message}";
        }
    }

    partial void OnIsMonitorPausedChanged(bool value)
    {
        if (!value) QueueMonitorRefresh();
    }

    private static async Task PollMonitorAsync(WeighingService service, int intervalMs, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await service.RequestWeightAsync(); }
            catch (Exception) { /* el protocolo ya informa el error por ErrorOccurred */ }
            try { await Task.Delay(intervalMs, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    // Si el visor no manda nada en 5 s se avisa una vez, con las causas habituales.
    private async Task WatchSilenceAsync(WeighingService service, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        try { await Task.Delay(5000, ct); }
        catch (OperationCanceledException) { return; }
        if (service.LastUpdateUtc < started)
            AppendMonitorLine("Sin datos del visor en 5 s. Revise: cable (TX/RX cruzados), velocidad y paridad, " +
                              "que el visor esté en transmisión continua o que el comando de consulta sea el correcto.");
    }

    private void OnMonitorTraffic(object? sender, RawTraffic t)
    {
        var arrow = t.Sent ? "→ PC envía" : "← visor";
        var line = $"{t.At:HH:mm:ss.fff} {arrow}  {FormatAscii(t.Data)}";
        if (MonitorShowHex) line += $"   [{string.Join(" ", t.Data.Select(b => b.ToString("X2")))}]";
        AppendMonitorLine(line);
    }

    private void OnMonitorReading()
    {
        var service = _monitorService;
        if (service is null) return;
        var weight = service.CurrentWeight;
        var stable = service.IsStable;
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            MonitorWeightText = $"{weight.ToString("#,0.###", CultureInfo.GetCultureInfo("es-CL"))} kg";
            if (stable) SetMonitorState("Stable", "Estable");
            else SetMonitorState("Unstable", "Inestable");
        });
    }

    private void SetMonitorState(string kind, string text)
    {
        MonitorStateKind = kind;
        MonitorStateText = text;
    }

    private void AppendMonitorLine(string line)
    {
        lock (_monitorGate)
        {
            _monitorLines.AddLast(line);
            while (_monitorLines.Count > MonitorMaxLines) _monitorLines.RemoveFirst();
        }
        QueueMonitorRefresh();
    }

    // Los visores pueden mandar decenas de tramas por segundo: el texto se refresca como mucho cada 150 ms.
    private void QueueMonitorRefresh()
    {
        if (IsMonitorPaused) return;
        lock (_monitorGate)
        {
            if (_monitorRefreshQueued) return;
            _monitorRefreshQueued = true;
        }

        _ = Task.Delay(150).ContinueWith(_ =>
        {
            string text;
            lock (_monitorGate)
            {
                _monitorRefreshQueued = false;
                text = string.Join(Environment.NewLine, _monitorLines);
            }
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                if (!IsMonitorPaused) MonitorText = text;
            });
        }, TaskScheduler.Default);
    }

    /// <summary>Texto legible de una trama: los caracteres de control se muestran como &lt;CR&gt;, &lt;LF&gt;, &lt;STX&gt;…</summary>
    public static string FormatAscii(byte[] data)
    {
        var sb = new StringBuilder(data.Length + 8);
        foreach (var b in data)
        {
            sb.Append(b switch
            {
                0x0D => "<CR>",
                0x0A => "<LF>",
                0x02 => "<STX>",
                0x03 => "<ETX>",
                0x09 => "<TAB>",
                >= 0x20 and < 0x7F => ((char)b).ToString(),
                _ => $"<{b:X2}>"
            });
        }
        return sb.ToString();
    }
}
