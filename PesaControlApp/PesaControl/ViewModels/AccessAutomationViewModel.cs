using System.ComponentModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Data;

namespace PesaControl.UI.ViewModels;

/// <summary>
/// Automatización de barrera y semáforo en el pesaje: lleva la configuración del puesto, vigila la báscula
/// y le pasa al <see cref="AccessFlowController"/> lo que ocurre (pesadas guardadas, botones del operador, fallas).
/// También hace de puente entre el controlador y el equipo conectado en Control (<see cref="IAccessOutputs"/>).
/// </summary>
public partial class AccessAutomationViewModel : ObservableObject, IAccessOutputs, IUnsavedChanges
{
    private readonly DatabaseService _dbService;
    private readonly ScaleManager _scaleManager;
    private readonly BarrierViewModel _barrierVm;
    private readonly TrafficLightViewModel _trafficLightVm;
    private readonly AccessFlowController _controller;
    private readonly DispatcherTimer _timer;
    private IAccessDeviceHealth? _health;
    private bool _ticking;

    /// <summary>Báscula vigilada: la de la última pesada guardada o, si no hay, la de entrada elegida en Pesaje.</summary>
    public Func<string>? DefaultScaleName { get; set; }
    private string? _lastWeighingScaleName;

    private readonly ModulesViewModel _modules;

    public AccessAutomationViewModel(DatabaseService dbService, ScaleManager scaleManager,
        BarrierViewModel barrierVm, TrafficLightViewModel trafficLightVm, ModulesViewModel modules)
    {
        _dbService = dbService;
        _modules = modules;
        _scaleManager = scaleManager;
        _barrierVm = barrierVm;
        _trafficLightVm = trafficLightVm;
        _controller = new AccessFlowController(this);
        _controller.StateChanged += (_, _) => RunOnUi(RefreshState);

        _editor = new EditorTracker(() => EditorTracker.Snap(EditEnabled, EditOpenOnEntry, EditOpenOnExit,
            EditThresholdText, EditCloseDelayText, EditIdleLightGreen, EditAutoConnect, EditHeartbeat));

        _barrierVm.ManualMoved += async (_, open) => await _controller.NotifyManualBarrierAsync(open);
        _barrierVm.PropertyChanged += OnBarrierPropertyChanged;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public AccessAutomationSettings Settings { get; private set; } = new();

    // ── Estado visible ─────────────────────────────────────

    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private AccessFlowState _state = AccessFlowState.Disabled;
    [ObservableProperty] private string _stateText = "Automatización apagada";

    public string StateTitle => State switch
    {
        AccessFlowState.Idle => "BÁSCULA LIBRE",
        AccessFlowState.Occupied => "VEHÍCULO EN BÁSCULA",
        AccessFlowState.Released => "PUEDE AVANZAR",
        AccessFlowState.Fault => "MODO SEGURO",
        _ => "MANUAL"
    };

    partial void OnStateChanged(AccessFlowState oldValue, AccessFlowState newValue)
    {
        OnPropertyChanged(nameof(StateTitle));
        // Modo seguro: el operador debe enterarse aunque esté en otra pantalla.
        if (newValue == AccessFlowState.Fault)
            AppLog.DeviceError("Automatización de acceso", "Barrera y semáforo",
                $"Modo seguro: {_controller.StatusText}");
        else if (oldValue == AccessFlowState.Fault)
            UI.Services.AlertCenter.Instance.Resolve("Automatización de acceso", "Barrera y semáforo");
    }

    private void RefreshState()
    {
        State = _controller.State;
        StateText = _controller.StatusText;
    }

    // ── Arranque ───────────────────────────────────────────

    /// <summary>Carga la configuración, conecta el equipo si así se pidió y empieza a vigilar la báscula.</summary>
    public async Task InitializeAsync(ControlsViewModel controls)
    {
        try
        {
            Settings = await _dbService.GetAccessAutomationAsync();
        }
        catch (Exception ex)
        {
            Settings = new AccessAutomationSettings();
            StateText = $"No se pudo leer la configuración: {ex.Message}";
        }

        await ReapplyAsync();
        _timer.Start();

        // Conectar solo con la automatización encendida: al abrir el puerto el Arduino se reinicia y mueve la barrera.
        if (IsEnabled && Settings.AutoConnect && !_barrierVm.IsConnected)
            await controls.ConnectByNameAsync(Settings.DeviceName);
    }

    /// <summary>
    /// Aplica la configuración teniendo en cuenta los módulos instalados: sin barrera ni semáforo
    /// la automatización queda apagada aunque esté marcada.
    /// </summary>
    public async Task ReapplyAsync()
    {
        var effective = Settings.Normalized();
        effective.Enabled = Settings.Enabled && _modules.AccessEnabled;
        IsEnabled = effective.Enabled;
        _health?.SetHeartbeat(effective.Enabled && effective.Heartbeat);
        await _controller.ApplySettingsAsync(effective, DateTime.Now);
        RefreshState();
    }

    /// <summary>Recuerda el equipo conectado a mano para conectarlo solo la próxima vez.</summary>
    public async Task RememberDeviceAsync(string deviceName)
    {
        if (Settings.DeviceName == deviceName) return;
        Settings.DeviceName = deviceName;
        try { await _dbService.SaveAccessAutomationAsync(Settings); }
        catch { /* preferencia: si no se guarda, se usará el primer equipo */ }
    }

    /// <summary>Semáforo en rojo y, si la báscula está vacía, barrera cerrada. Al cerrar la ventana.</summary>
    public async Task ShutdownAsync()
    {
        _timer.Stop();
        var safe = _controller.EnterSafeStateAsync();
        await Task.WhenAny(safe, Task.Delay(TimeSpan.FromSeconds(3)));
    }

    // ── Avisos del pesaje ─────────────────────────────────

    /// <summary>Se llama con la pesada ya guardada. Nunca lanza: una falla de la barrera no debe perder el pesaje.</summary>
    public async Task NotifyWeighingSavedAsync(WeighingStage stage, string scaleName)
    {
        try
        {
            _lastWeighingScaleName = scaleName;
            await _controller.UpdateAsync(Snapshot(), DateTime.Now);
            await _controller.NotifyWeighingSavedAsync(stage);
        }
        catch (Exception ex)
        {
            AppLog.Error("Automatización de acceso", "Error tras guardar la pesada", ex);
            StateText = $"Error en la automatización: {ex.Message}";
        }
    }

    private async Task TickAsync()
    {
        if (_ticking) return;
        _ticking = true;
        try
        {
            await _controller.UpdateAsync(Snapshot(), DateTime.Now);
        }
        catch (Exception ex)
        {
            AppLog.Error("Automatización de acceso", "Error en el ciclo de la automatización", ex);
            StateText = $"Error en la automatización: {ex.Message}";
        }
        finally
        {
            _ticking = false;
        }
    }

    private ScaleSnapshot Snapshot()
    {
        var name = _lastWeighingScaleName ?? DefaultScaleName?.Invoke();
        var scale = (name is null ? null : _scaleManager.GetByName(name)) ?? _scaleManager.FirstOrDefault;
        return scale is null
            ? new ScaleSnapshot(0, false)
            : new ScaleSnapshot(scale.CurrentWeight, scale.IsConnected);
    }

    // ── IAccessOutputs (lo que el controlador manda al equipo) ──

    public bool HasBarrier => _modules.BarrierEnabled && _barrierVm.IsConnected && _barrierVm.HasBarrier;
    public bool HasTrafficLight => _modules.TrafficLightEnabled && _trafficLightVm.IsConnected && _trafficLightVm.HasTrafficLight;
    public bool IsHealthy => _barrierVm.IsConnected && (_health?.IsHealthy ?? true);

    public Task<bool> SetLightAsync(TrafficLightColor color) => _trafficLightVm.SetColorSafeAsync(color);
    public Task<bool> SetBarrierAsync(bool open) => _barrierVm.TrySetOpenAsync(open);

    private void OnBarrierPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(BarrierViewModel.IsConnected)) return;

        if (_health != null)
        {
            _health.OutputsReset -= OnOutputsReset;
            _health = null;
        }

        if (_barrierVm.IsConnected && _barrierVm.Service is IAccessDeviceHealth health)
        {
            _health = health;
            _health.OutputsReset += OnOutputsReset;
            _health.SetHeartbeat(IsEnabled && Settings.Heartbeat);
        }

        // Equipo recién conectado (el Arduino se reinicia al abrir el puerto): volver a mandar el estado
        _controller.InvalidateOutputs();
    }

    private void OnOutputsReset(object? sender, EventArgs e) => _controller.InvalidateOutputs();

    // ── Editor de la configuración (Configuración › Control) ──

    private readonly EditorTracker _editor;

    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private bool _editEnabled;
    [ObservableProperty] private bool _editOpenOnEntry;
    [ObservableProperty] private bool _editOpenOnExit;
    [ObservableProperty] private string _editThresholdText = "";
    [ObservableProperty] private string _editCloseDelayText = "";
    [ObservableProperty] private bool _editIdleLightGreen;
    [ObservableProperty] private bool _editAutoConnect;
    [ObservableProperty] private bool _editHeartbeat;
    [ObservableProperty] private string _editorError = "";

    /// <summary>Opciones del color con la báscula libre (índice 0 = verde, 1 = rojo).</summary>
    public string[] IdleLightOptions => ["Verde: el vehículo puede subir", "Rojo: espera la indicación del operador"];

    public int EditIdleLightIndex
    {
        get => EditIdleLightGreen ? 0 : 1;
        set { EditIdleLightGreen = value == 0; OnPropertyChanged(); }
    }

    partial void OnIsEditorOpenChanged(bool value) { if (!value) _editor.End(); }

    public bool HasUnsavedChanges => IsEditorOpen && _editor.IsDirty;
    public string UnsavedChangesDescription => "Automatización";

    public async Task<bool> SaveChangesAsync()
    {
        await SaveAsync();
        return !IsEditorOpen;
    }

    public void DiscardChanges() => Cancel();

    [RelayCommand]
    private void OpenEditor()
    {
        EditEnabled = Settings.Enabled;
        EditOpenOnEntry = Settings.OpenBarrierOnEntry;
        EditOpenOnExit = Settings.OpenBarrierOnExit;
        EditThresholdText = Settings.VehicleThresholdKg.ToString("0", CultureInfo.CurrentCulture);
        EditCloseDelayText = Settings.CloseDelaySeconds.ToString(CultureInfo.CurrentCulture);
        EditIdleLightGreen = Settings.IdleLightGreen;
        OnPropertyChanged(nameof(EditIdleLightIndex));
        EditAutoConnect = Settings.AutoConnect;
        EditHeartbeat = Settings.Heartbeat;
        EditorError = "";
        _editor.Begin();
        IsEditorOpen = true;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!decimal.TryParse(EditThresholdText, NumberStyles.Number, CultureInfo.CurrentCulture, out var threshold)
            || threshold < AccessAutomationSettings.MinThresholdKg)
        {
            EditorError = $"El peso mínimo de vehículo debe ser un número de al menos {AccessAutomationSettings.MinThresholdKg} kg.";
            return;
        }

        if (!int.TryParse(EditCloseDelayText, NumberStyles.Integer, CultureInfo.CurrentCulture, out var delay)
            || delay < 0 || delay > AccessAutomationSettings.MaxCloseDelaySeconds)
        {
            EditorError = $"La espera para cerrar debe ser de 0 a {AccessAutomationSettings.MaxCloseDelaySeconds} segundos.";
            return;
        }

        var settings = new AccessAutomationSettings
        {
            Enabled = EditEnabled,
            OpenBarrierOnEntry = EditOpenOnEntry,
            OpenBarrierOnExit = EditOpenOnExit,
            VehicleThresholdKg = threshold,
            CloseDelaySeconds = delay,
            IdleLightGreen = EditIdleLightGreen,
            AutoConnect = EditAutoConnect,
            Heartbeat = EditHeartbeat,
            DeviceName = Settings.DeviceName
        };

        try
        {
            await _dbService.SaveAccessAutomationAsync(settings);
        }
        catch (Exception ex)
        {
            EditorError = $"No se pudo guardar: {ex.Message}";
            return;
        }

        Settings = settings;
        await ReapplyAsync();
        IsEditorOpen = false;
    }

    [RelayCommand]
    private void Cancel()
    {
        IsEditorOpen = false;
        EditorError = "";
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
