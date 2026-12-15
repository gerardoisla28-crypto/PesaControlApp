using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Licensing;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Data;
using PesaControl.Data.Services.Erp;
using PesaControl.UI.Services;

namespace PesaControl.UI.ViewModels;

/// <summary>Una fila de la cola de envíos a SAP en Configuración › SAP.</summary>
public sealed class ErpExportRow(ErpExport e)
{
    public int Id { get; } = e.Id;
    public string Ticket { get; } = e.WeighingRecord?.TicketNumber ?? $"#{e.WeighingRecordId}";
    public string Movement { get; } = e.WeighingRecord?.MovementType switch
    {
        MovementType.Receipt => "Recepción",
        MovementType.Dispatch => "Despacho",
        _ => ""
    };
    public DateTime CreatedAt { get; } = e.CreatedAt;
    public string StatusText { get; } = (e.Event, e.Status) switch
    {
        (ErpEvent.Cancelled, _) => "Anulado: revisar en SAP",
        (_, ErpExportStatus.Pending) => "En cola",
        (_, ErpExportStatus.Sent) => "Enviado",
        (_, ErpExportStatus.Failed) => $"Reintento a las {e.NextAttemptAt:HH:mm}",
        (_, ErpExportStatus.NeedsReview) => "Revisar",
        (_, ErpExportStatus.Discarded) => "Descartado",
        _ => e.Status.ToString()
    };
    public string Detail { get; } = e.Status == ErpExportStatus.Sent ? e.ExternalDocument ?? "" : e.LastError ?? "";
    public bool CanRetry { get; } = e.Event == ErpEvent.Completed && e.Status is ErpExportStatus.Failed or ErpExportStatus.NeedsReview;
    public bool CanDiscard { get; } = e.Status is ErpExportStatus.Pending or ErpExportStatus.Failed or ErpExportStatus.NeedsReview;
}

/// <summary>
/// Módulo SAP (de pago): clave de activación del equipo, configuración, cola de envíos y envío en segundo plano.
/// Una sola instancia la comparten Pesaje (campos de recepción/despacho), Catálogos (códigos SAP) y Configuración › SAP.
/// Si SAP no responde, los pesajes se guardan igual y se envían cuando vuelva.
/// </summary>
public partial class SapModuleViewModel : ObservableObject, IAsyncDisposable
{
    public const string AlertArea = "SAP";
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly DatabaseService _db;
    private readonly ErpOutboxService _outbox;
    private readonly LicenseVerifier _verifier;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    public SapModuleViewModel(DatabaseService db, LicenseVerifier? verifier = null)
    {
        _db = db;
        _outbox = new ErpOutboxService(db);
        _verifier = verifier ?? LicenseVerifier.Default;
        MachineCode = MachineIdentity.Current;
    }

    /// <summary>Código de este equipo que el cliente envía para recibir su clave.</summary>
    public string MachineCode { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(IsLicensed))]
    private LicenseCheck _license = new(LicenseState.Missing, null);

    public bool IsLicensed => License.IsValid;

    /// <summary>Configuración guardada (la que usa el envío).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    private SapSettings _settings = new();

    /// <summary>Clave válida y envío encendido: Pesaje y Catálogos muestran los campos de SAP.</summary>
    public bool IsActive => IsLicensed && Settings.Enabled;

    [ObservableProperty] private string _queueSummary = "";
    [ObservableProperty] private bool _isSending;
    public ObservableCollection<ErpExportRow> Queue { get; } = [];

    /// <summary>Cambió la activación o la configuración.</summary>
    public event EventHandler? Changed;

    public async Task LoadAsync()
    {
        Settings = await _db.GetSapSettingsAsync();
        License = _verifier.Check(await _db.GetSettingAsync(DatabaseService.SapLicenseKey), PaidModules.Sap, MachineCode,
            DateOnly.FromDateTime(DateTime.Today));
        if (License.State == LicenseState.Expired && Settings.Enabled)
            AppLog.Warning(AlertArea, License.Describe() + " Los pesajes ya no se envían a SAP.");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Comprueba y guarda una clave de activación. Devuelve el resultado para mostrarlo.</summary>
    public async Task<LicenseCheck> ActivateAsync(string key)
    {
        var check = _verifier.Check(key, PaidModules.Sap, MachineCode, DateOnly.FromDateTime(DateTime.Today));
        if (check.IsValid)
        {
            await _db.SetSettingAsync(DatabaseService.SapLicenseKey, new string(key.Where(c => !char.IsWhiteSpace(c)).ToArray()));
            License = check;
            Changed?.Invoke(this, EventArgs.Empty);
            Start();
        }
        return check;
    }

    public async Task SaveSettingsAsync(SapSettings settings)
    {
        await _db.SaveSapSettingsAsync(settings);
        Settings = await _db.GetSapSettingsAsync();
        Changed?.Invoke(this, EventArgs.Empty);
        if (IsActive) TriggerSend();
    }

    /// <summary>Crea el conector de la edición configurada.</summary>
    public static IErpConnector CreateConnector(SapSettings settings) => settings.Edition switch
    {
        SapEdition.S4Hana => new SapS4Connector(settings),
        _ => new SapB1Connector(settings)
    };

    public async Task<string> TestConnectionAsync(SapSettings settings, CancellationToken ct)
    {
        await using var connector = CreateConnector(settings);
        return await connector.TestConnectionAsync(ct);
    }

    // ── Pesaje ───────────────────────────────────────────────

    /// <summary>Lo llama Pesaje al completar la salida. Nunca lanza: el pesaje ya quedó guardado.</summary>
    public async Task OnWeighingCompletedAsync(int weighingId)
    {
        if (!IsActive) return;
        try
        {
            if (await _outbox.EnqueueCompletedAsync(weighingId, Settings)) TriggerSend();
        }
        catch (Exception ex)
        {
            AppLog.Error(AlertArea, "No se pudo poner el pesaje en la cola de envío a SAP", ex);
        }
    }

    // ── Envío en segundo plano ───────────────────────────────

    /// <summary>Arranca el envío periódico (una vez). Sin módulo activo cada vuelta no hace nada.</summary>
    public void Start() => _loop ??= Task.Run(() => RunAsync(_stop.Token));

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            await SendDueAsync(ct);
        } while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Envía ya lo pendiente (sin esperar la próxima vuelta).</summary>
    public void TriggerSend() => _ = Task.Run(() => SendDueAsync(_stop.Token));

    private async Task SendDueAsync(CancellationToken ct)
    {
        if (!IsActive || !await _sendGate.WaitAsync(0, ct)) return;
        try
        {
            OnUi(() => IsSending = true);
            await using var connector = CreateConnector(Settings);
            var result = await _outbox.ProcessDueAsync(connector, ct);
            if (result.Sent > 0 && result.Failed == 0)
                AlertCenter.Instance.Resolve(AlertArea, AlertArea);
            if (result.Failed + result.NeedsReview > 0)
                await ReportProblemsAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            AppLog.DeviceError(AlertArea, AlertArea, $"No se pudo enviar a SAP: {ex.Message}");
        }
        finally
        {
            _sendGate.Release();
            OnUi(() => IsSending = false);
            await RefreshQueueAsync();
        }
    }

    private async Task ReportProblemsAsync()
    {
        var latest = (await _outbox.GetRecentAsync(sentDays: 0, limit: 20))
            .FirstOrDefault(e => e.Status is ErpExportStatus.Failed or ErpExportStatus.NeedsReview);
        if (latest is not null)
            AppLog.DeviceError(AlertArea, AlertArea, $"Ticket {latest.WeighingRecord?.TicketNumber}: {latest.LastError}");
    }

    [RelayCommand]
    public async Task RefreshQueueAsync()
    {
        try
        {
            var rows = (await _outbox.GetRecentAsync()).Select(e => new ErpExportRow(e)).ToList();
            var summary = await _outbox.GetSummaryAsync();
            OnUi(() =>
            {
                Queue.Clear();
                foreach (var row in rows) Queue.Add(row);
                QueueSummary = $"En cola: {summary.Pending} · Con error: {summary.Failed} · Para revisar: {summary.NeedsReview} · Enviados hoy: {summary.SentToday}";
            });
        }
        catch (Exception ex)
        {
            AppLog.Error(AlertArea, "No se pudo leer la cola de envíos a SAP", ex);
        }
    }

    [RelayCommand]
    private async Task RetryAsync(ErpExportRow? row)
    {
        if (row is null) return;
        await _outbox.RetryAsync(row.Id);
        TriggerSend();
        await RefreshQueueAsync();
    }

    [RelayCommand]
    private async Task DiscardAsync(ErpExportRow? row)
    {
        if (row is null) return;
        var answer = MessageBox.Show(
            $"¿Sacar el ticket {row.Ticket} de la cola? No se enviará a SAP (por ejemplo, porque ya se registró a mano).",
            "Cola de envíos a SAP", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        await _outbox.DiscardAsync(row.Id);
        await RefreshQueueAsync();
    }

    [RelayCommand]
    private void SendNow() => TriggerSend();

    private static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_loop is not null)
        {
            try { await _loop; } catch (OperationCanceledException) { }
        }
        _stop.Dispose();
    }
}
