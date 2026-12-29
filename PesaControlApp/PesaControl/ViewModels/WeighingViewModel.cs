using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Data;
using PesaControl.Data.Repositories;
using PesaControl.UI.Services;

namespace PesaControl.UI.ViewModels;

public partial class WeighingViewModel : ObservableObject
{
    private readonly ScaleManager _scaleManager;
    private readonly IWeighingDataService _dataService;
    private readonly DatabaseService? _dbService;
    private PhotoCaptureService? _photoCapture;

    private WeighingRecord? _currentRecord;

    public WeighingViewModel(ScaleManager scaleManager, IWeighingDataService dataService, DatabaseService? dbService = null)
    {
        _scaleManager = scaleManager;
        _dataService = dataService;
        _dbService = dbService;

        DriversView = CollectionViewSource.GetDefaultView(AllDrivers);
        DriversView.Filter = FilterDriver;

        WireScaleEvents();
        _ = LoadCatalogsAsync();
        _ = LoadActiveWeighingsAsync();
        _ = LoadDriversAsync();
        _ = InitializeScalesAsync();
        _ = LoadStableWeightTimeoutAsync();
        _ = LoadMopAsync();
    }

    // ── Scale displays ─────────────────────────────────────

    public ObservableCollection<ScaleDisplay> ScaleDisplays { get; } = [];
    public ObservableCollection<string> AvailableScaleNames { get; } = [];
    public bool IsMultiScale => ScaleDisplays.Count > 1;

    private async Task InitializeScalesAsync()
    {
        SyncScaleDisplays();

        var entryScale = ScaleDisplays.FirstOrDefault(d => d.Name == EntryScaleName);
        if (entryScale != null)
            EntryWeightText = WeightFormat.FormatKg(entryScale.Weight, DecimalsOf(entryScale.Id));

        var exitScale = ScaleDisplays.FirstOrDefault(d => d.Name == ExitScaleName);
        if (exitScale != null)
            ExitWeightText = WeightFormat.FormatKg(exitScale.Weight, DecimalsOf(exitScale.Id));

        OnPropertyChanged(nameof(IsMultiScale));
    }

    /// <summary>Se llama al agregar, editar o eliminar una báscula: ajusta los recuadros de la pantalla principal.</summary>
    private int DecimalsOf(int scaleId) => _scaleManager.GetById(scaleId)?.WeightDecimals ?? 0;

    public void RefreshScaleNames() => SyncScaleDisplays();

    // Id 0 = recuadro de reserva: la pantalla principal nunca queda sin recuadro de peso.
    private const int PlaceholderScaleId = 0;

    private void SyncScaleDisplays()
    {
        RunOnUi(() =>
        {
            var scales = _scaleManager.Scales;

            // Quitar los recuadros de básculas que ya no existen, y el de reserva si ya hay básculas reales.
            foreach (var d in ScaleDisplays.ToList())
            {
                var obsolete = d.Id == PlaceholderScaleId
                    ? scales.Count > 0
                    : !scales.Any(s => s.Config.Id == d.Id);
                if (obsolete)
                    ScaleDisplays.Remove(d);
            }

            // Agregar los nuevos y refrescar el nombre de los existentes.
            foreach (var scale in scales)
            {
                var display = ScaleDisplays.FirstOrDefault(d => d.Id == scale.Config.Id);
                if (display is null)
                {
                    ScaleDisplays.Add(new ScaleDisplay(scale.Config.Id, scale.Name)
                    {
                        Decimals = scale.WeightDecimals,
                        Weight = scale.CurrentWeight,
                        IsStable = scale.IsStable,
                        IsConnected = scale.IsConnected,
                        StatusText = scale.IsConnected ? "Conectado" : "Desconectado",
                        IsSimulator = ProtocolCatalog.IsSimulator(scale.Config.ProtocolType)
                    });
                }
                else
                {
                    display.Name = scale.Config.Name;
                    display.IsSimulator = ProtocolCatalog.IsSimulator(scale.Config.ProtocolType);
                }
            }

            if (ScaleDisplays.Count == 0)
                ScaleDisplays.Add(new ScaleDisplay(PlaceholderScaleId, "Báscula 1"));

            // Solo se reconstruye la lista de nombres si cambió, para no perder la selección de entrada/salida.
            var names = scales.Select(s => s.Name).ToList();
            if (!AvailableScaleNames.SequenceEqual(names))
            {
                AvailableScaleNames.Clear();
                foreach (var name in names)
                    AvailableScaleNames.Add(name);
            }

            if (!AvailableScaleNames.Contains(EntryScaleName))
                EntryScaleName = AvailableScaleNames.FirstOrDefault() ?? "";
            if (!AvailableScaleNames.Contains(ExitScaleName))
                ExitScaleName = AvailableScaleNames.Count > 1 ? AvailableScaleNames[1] : AvailableScaleNames.FirstOrDefault() ?? "";

            OnPropertyChanged(nameof(IsMultiScale));
        });
    }

    // ── Captured weights (solo lectura, se llenan al pesar) ──

    [ObservableProperty] private string _entryWeightText = "0 kg";
    [ObservableProperty] private string _exitWeightText = "0 kg";

    private bool _exitCaptured;

    // ── Scale selectors ────────────────────────────────────

    [ObservableProperty] private string _entryScaleName = "";
    [ObservableProperty] private string _exitScaleName = "";

    // ── Status display ─────────────────────────────────────

    [ObservableProperty] private string _weightDisplay = "0kg";
    [ObservableProperty] private string _connectionStatus = "Desconectado";
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isStable;
    [ObservableProperty] private string _statusMessage = "Listo";
    // El mensaje de estado se resalta (naranja) cuando es un aviso que el operador debe atender.
    [ObservableProperty] private bool _isStatusWarning;
    [ObservableProperty] private bool _isWeighingIn;

    partial void OnStatusMessageChanged(string value) => IsStatusWarning = false;

    private void ShowWarning(string message)
    {
        StatusMessage = message;
        IsStatusWarning = true;
    }

    // ── Peso estable ──────────────────────────────────────
    // Entrada y salida solo registran un peso que la báscula informa como estable y reciente.
    // Si no lo está al pulsar, se espera hasta el tiempo configurado (Configuración → Puesto).

    public const string StableWeightTimeoutKey = "stable_weight_timeout_s";
    public const int DefaultStableWeightTimeoutSeconds = 10;
    public const int MaxStableWeightTimeoutSeconds = 120;

    private int _stableWeightTimeoutSeconds = DefaultStableWeightTimeoutSeconds;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RegisterWeighingCommand), nameof(OpenInPlantCommand), nameof(CancelWeighingCommand),
        nameof(RemoveFromPlantCommand), nameof(CorrectPlateCommand),
        nameof(CaptureAxleCommand), nameof(UndoAxleCommand), nameof(ClearAxlesCommand))]
    private bool _isWaitingForStableWeight;

    private bool CanRegisterWeight() => !IsWaitingForStableWeight;

    public void SetStableWeightTimeout(int seconds)
        => _stableWeightTimeoutSeconds = Math.Clamp(seconds, 0, MaxStableWeightTimeoutSeconds);

    private async Task LoadStableWeightTimeoutAsync()
    {
        if (_dbService is null) return;
        try
        {
            SetStableWeightTimeout(await _dbService.GetIntAsync(StableWeightTimeoutKey, DefaultStableWeightTimeoutSeconds));
        }
        catch
        {
            // Sin acceso a la base se usa el valor por defecto.
        }
    }

    /// <summary>
    /// Devuelve el peso de la báscula en cuanto está estable, o null si no se estabiliza a tiempo o se desconecta.
    /// En ese caso deja un aviso para el operador y no se debe registrar nada.
    /// </summary>
    private async Task<decimal?> WaitForStableWeightAsync(ScaleInstance scale)
    {
        if (scale.HasFreshStableWeight)
            return scale.CurrentWeight;

        var timeoutSeconds = _stableWeightTimeoutSeconds;
        var timeout = TimeSpan.FromSeconds(timeoutSeconds);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        IsWaitingForStableWeight = true;
        try
        {
            while (watch.Elapsed < timeout)
            {
                var remaining = (int)Math.Ceiling((timeout - watch.Elapsed).TotalSeconds);
                ShowWarning($"Esperando peso estable en {scale.Name}… ({remaining} s). Mantenga el camión detenido.");

                await Task.Delay(100);

                if (!scale.IsConnected)
                {
                    ShowWarning($"No se registró el peso: la báscula {scale.Name} se desconectó.");
                    return null;
                }
                if (scale.HasFreshStableWeight)
                    return scale.CurrentWeight;
            }
        }
        finally
        {
            IsWaitingForStableWeight = false;
        }

        ShowWarning(timeoutSeconds == 0
            ? $"No se registró el peso: la báscula {scale.Name} no está estable. Espere a que el indicador se ponga verde y vuelva a intentar."
            : $"No se registró el peso: la báscula {scale.Name} no se estabilizó en {timeoutSeconds} s. "
              + "Verifique que el camión esté detenido y sin nadie sobre la plataforma, y vuelva a intentar.");
        return null;
    }

    // Los pesos llegan desde el hilo del puerto serie, que puede seguir activo mientras la app se cierra:
    // si ya no hay aplicación o está cerrándose, se ignora el evento en vez de fallar con un puntero nulo.
    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;

        if (dispatcher.CheckAccess())
            action();
        else
            dispatcher.Invoke(action);
    }

    // ── Scale events ──────────────────────────────────────

    private void WireScaleEvents()
    {
        foreach (var scale in _scaleManager.Scales)
        {
            var svc = scale.Service;
            svc.WeightUpdated += (_, w) => OnScaleWeightUpdated(scale);
            svc.StabilityChanged += (_, stable) => OnScaleStabilityChanged(scale, stable);
            svc.ConnectionChanged += (_, connected) => OnScaleConnectionChanged(scale, connected);
            svc.ErrorOccurred += (_, err) => OnScaleError(scale, err);
        }

        _scaleManager.ScaleAdded += (_, scale) =>
        {
            var svc = scale.Service;
            svc.WeightUpdated += (_, w) => OnScaleWeightUpdated(scale);
            svc.StabilityChanged += (_, stable) => OnScaleStabilityChanged(scale, stable);
            svc.ConnectionChanged += (_, connected) => OnScaleConnectionChanged(scale, connected);
            svc.ErrorOccurred += (_, err) => OnScaleError(scale, err);
        };
    }

    private void OnScaleWeightUpdated(ScaleInstance scale)
    {
        RunOnUi(() =>
        {
            var display = ScaleDisplays.FirstOrDefault(d => d.Id == scale.Config.Id);
            if (display != null)
            {
                display.Decimals = scale.WeightDecimals;
                display.Weight = scale.CurrentWeight;
            }

            WeightDisplay = WeightFormat.Format(scale.CurrentWeight, scale.WeightDecimals) + "kg";
            IsReading = true;
            LastReadingTime = DateTime.Now.ToString("HH:mm:ss.fff");
            IsConnected = _scaleManager.Scales.Any(s => s.IsConnected);
            ConnectionStatus = IsConnected ? "Conectado" : "Desconectado";

            if (!IsWeighingIn && scale.Name == EntryScaleName)
                EntryWeightText = WeightFormat.FormatKg(scale.CurrentWeight, scale.WeightDecimals);

            if (scale.Name == CurrentPassScaleName)
            {
                ObserveAxleWeighing(scale);
                UpdateMopCheck();
            }
            if (IsMixedLoadActive && IsWeighingIn && scale.Name == ExitScaleName) UpdateProductLinesPreview();

            if (!_exitCaptured && scale.Name == ExitScaleName)
                ExitWeightText = WeightFormat.FormatKg(scale.CurrentWeight, scale.WeightDecimals);
        });
    }

    private void OnScaleStabilityChanged(ScaleInstance scale, bool stable)
    {
        RunOnUi(() =>
        {
            var display = ScaleDisplays.FirstOrDefault(d => d.Id == scale.Config.Id);
            if (display != null)
                display.IsStable = stable;
            IsStable = stable;
        });
    }

    private void OnScaleConnectionChanged(ScaleInstance scale, bool connected)
    {
        RunOnUi(() =>
        {
            var display = ScaleDisplays.FirstOrDefault(d => d.Id == scale.Config.Id);
            if (display != null)
            {
                display.IsConnected = connected;
                display.StatusText = connected ? "Conectado" : "Desconectado";
            }

            IsConnected = _scaleManager.Scales.Any(s => s.IsConnected);
            ConnectionStatus = IsConnected ? "Conectado" : "Desconectado";
            if (!connected)
                StatusMessage = $"Báscula {scale.Name} desconectada";
            else
                AlertCenter.Instance.Resolve(ScaleAlertArea, scale.Name);
        });
    }

    /// <summary>Área con la que se registran los errores de báscula (la franja de avisos los agrupa por ella).</summary>
    public const string ScaleAlertArea = "Báscula";

    private void OnScaleError(ScaleInstance scale, string error)
    {
        AppLog.DeviceError(ScaleAlertArea, scale.Name, error);
        RunOnUi(() =>
        {
            StatusMessage = $"{scale.Name}: {error}";
        });
    }

    // ── Operator (usuario con sesión iniciada) / Driver dropdown ──

    public ObservableCollection<Driver> AllDrivers { get; } = [];
    public ICollectionView DriversView { get; }

    [ObservableProperty] private bool _isDriverDropdownOpen;
    [ObservableProperty] private string _operatorName = "";
    [ObservableProperty] private string _driverName = "";

    // El operador de cada pesaje es quien tiene la sesión abierta: no se elige.
    private string _sessionOperatorName = "";

    public void SetCurrentUser(User user)
    {
        _sessionOperatorName = string.IsNullOrWhiteSpace(user.FullName) ? user.Username : user.FullName;
        if (!IsWeighingIn && SelectedRecord is null)
            OperatorName = _sessionOperatorName;
    }

    partial void OnSelectedCompanyChanged(Company? value) => DriversView.Refresh();

    partial void OnDriverNameChanged(string value)
    {
        DriversView.Refresh();
        if (!string.IsNullOrWhiteSpace(value))
        {
            bool exacto = AllDrivers.Any(d => d.FullName.Equals(value, StringComparison.OrdinalIgnoreCase));
            if (!exacto) IsDriverDropdownOpen = true;
        }
    }

    private bool FilterDriver(object obj)
    {
        if (obj is not Driver d) return false;
        if (SelectedCompany is not null && d.CompanyId != SelectedCompany.Id) return false;
        if (!string.IsNullOrEmpty(DriverName) && !d.FullName.Contains(DriverName, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    // ── Form fields ────────────────────────────────────────

    [ObservableProperty] private string _licensePlate = "";
    /// <summary>Número de guía de despacho (opcional; lo pide el certificado MOP).</summary>
    [ObservableProperty] private string _dispatchGuide = "";
    /// <summary>Observaciones del pesaje (opcional). Se guardan en Notes y se imprimen en el ticket.</summary>
    [ObservableProperty] private string _observations = "";
    [ObservableProperty] private string _plateCountry = "CL";
    [ObservableProperty] private Product? _selectedProduct;
    [ObservableProperty] private Company? _selectedCompany;
    [ObservableProperty] private WeighingRecord? _selectedRecord;

    partial void OnSelectedRecordChanged(WeighingRecord? value)
    {
        if (value == null) return;

        LicensePlate = value.LicensePlate;
        PlateCountry = value.PlateCountry;
        DispatchGuide = value.DispatchGuide ?? "";
        Observations = value.Notes ?? "";
        SelectedWeighingType = value.WeighingType;
        if (value.WeighingType == WeighingType.Service) ServiceWithTare = !value.IsSinglePass;
        ErpDocumentRef = value.ErpDocumentRef ?? "";
        OperatorName = value.OperatorName;
        DriverName = value.DriverName;
        SelectedProduct = Products.FirstOrDefault(p => p.Id == value.ProductId);
        SelectedCompany = Companies.FirstOrDefault(c => c.Id == value.CompanyId);
        _currentRecord = value.Status == WeighingStatus.WeighingIn ? value : null;
        ClearAxleWeighing();   // los pesos por eje sin registrar eran de otro camión
        LoadProductLines(value);
        IsWeighingIn = value.Status == WeighingStatus.WeighingIn;
        EntryWeightText = WeightFormat.FormatKg(value.GrossWeight, value.WeightDecimals);
        if (value.TareWeight > 0)
            ExitWeightText = WeightFormat.FormatKg(value.TareWeight, value.WeightDecimals);
        if (value.LegalMaxKg is not null)
            SelectedRodado = Rodados.FirstOrDefault(r => r.Code == value.MopCode && !string.IsNullOrEmpty(r.Code))
                             ?? Rodados.FirstOrDefault(r => string.Join(" ", MopCalculator.ParseGroups(r.Groups)) == value.AxleGroups);
                StatusMessage = $"Cargado: {value.TicketNumber} - {value.LicensePlate}";
    }

    public ObservableCollection<Product> Products { get; } = [];
    public ObservableCollection<Company> Companies { get; } = [];
    public ObservableCollection<WeighingRecord> ActiveWeighings { get; } = [];
    public ObservableCollection<string> Countries { get; } =
    [
        "CL", "AR", "BR", "PY", "UY", "BO", "PE", "CO", "MX", "EC"
    ];

    // ── Sidebar VMs (set externally by DashboardWindow) ────

    public CameraViewModel? CameraVM { get; set; }
    public ControlsViewModel? ControlsVM { get; set; }

    /// <summary>Barrera y semáforo automáticos (null = sin automatización).</summary>
    public AccessAutomationViewModel? AccessAutomation { get; set; }

    /// <summary>Módulos adicionales instalados (cámara, barrera, semáforo).</summary>
    public ModulesViewModel? Modules { get; set; }

    /// <summary>Módulo SAP (de pago). Con el módulo activo se piden recepción/despacho y el documento SAP.</summary>
    public SapModuleViewModel? Sap { get; set; }

    // ── SAP: documento ──────────────────────────────────────
    // Recepción o despacho lo da el tipo de pesaje (WeighingViewModel.Type.cs).

    /// <summary>Número de la orden de compra (recepción) o del pedido (despacho) en SAP. Opcional.</summary>
    [ObservableProperty] private string _erpDocumentRef = "";

    // En S/4HANA el despacho se contabiliza sobre la entrega de salida; en Business One, sobre el pedido.
    public string ErpDocumentLabel => MovementType != MovementType.Dispatch ? "N° orden de compra SAP"
        : Sap?.Settings.Edition == SapEdition.S4Hana ? "N° entrega SAP" : "N° pedido SAP";

    private string? NormalizedErpRef()
    {
        var text = ErpDocumentRef.Trim();
        return text.Length == 0 ? null : text.Length > 30 ? text[..30] : text;
    }

    // ── Display helpers ────────────────────────────────────

    [ObservableProperty] private string _lastReadingTime = "";
    [ObservableProperty] private bool _isReading;
    [ObservableProperty] private string _rawData = "";

    // ── Connect / Disconnect ───────────────────────────────

    [RelayCommand]
    private async Task ConnectAsync()
    {
        StatusMessage = "Conectando...";
        try
        {
            await _scaleManager.ConnectAllAsync();

            var connected = _scaleManager.Scales.Count(s => s.IsConnected);
            var total = _scaleManager.Scales.Count;

            foreach (var scale in _scaleManager.Scales.Where(s => !s.IsConnected))
                AppLog.DeviceError(ScaleAlertArea, scale.Name, "No se pudo conectar con el indicador de la báscula");

            if (connected == 0)
                StatusMessage = "Error: no se pudo conectar. Verifique puerto COM, cable y configuración.";
            else if (connected < total)
                StatusMessage = $"{connected}/{total} básculas conectadas";
            else
                StatusMessage = "Conectado correctamente";
        }
        catch (Exception ex)
        {
            AppLog.Error(ScaleAlertArea, "Error al conectar las básculas", ex);
            StatusMessage = $"Error de conexión: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        try
        {
            StatusMessage = "Desconectando...";
            await _scaleManager.DisconnectAllAsync();
            StatusMessage = "Desconectado correctamente";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error al desconectar: {ex.Message}";
        }
    }

    // ── Weigh-in ───────────────────────────────────────────

    private async Task StartWeighInAsync()
    {
        if (string.IsNullOrWhiteSpace(LicensePlate))
        {
            StatusMessage = "Complete la patente";
            return;
        }

        var scale = _scaleManager.GetByName(EntryScaleName);
        if (scale == null || !scale.IsConnected)
        {
            StatusMessage = $"Báscula {EntryScaleName} no disponible";
            return;
        }
        if (!CheckProductLinesBeforeWeighing())
            return;

        var stableWeight = await WaitForStableWeightAsync(scale);
        if (stableWeight is null)
            return;
        var grossWeight = stableWeight.Value;
        if (!TryFinishAxleWeighing(grossWeight, out var axleWeights))
            return;

        _exitCaptured = false;
        var currentExitScale = _scaleManager.GetByName(ExitScaleName);
        if (currentExitScale != null)
            ExitWeightText = WeightFormat.FormatKg(currentExitScale.CurrentWeight, currentExitScale.WeightDecimals);

        if (grossWeight == 0)
        {
            StatusMessage = "Advertencia: peso de entrada en 0. Verifique la báscula.";
        }

        _currentRecord = new WeighingRecord
        {
            WeighInTime = DateTime.Now,
            LicensePlate = LicensePlate.Trim().ToUpper(),
            PlateCountry = PlateCountry,
            OperatorName = (string.IsNullOrWhiteSpace(_sessionOperatorName) ? OperatorName : _sessionOperatorName).Trim(),
            DriverName = DriverName.Trim(),
            ProductId = SelectedProduct?.Id,
            CompanyId = SelectedCompany?.Id,
            Status = WeighingStatus.WeighingIn,
            GrossWeight = grossWeight,
            WeightDecimals = scale.WeightDecimals,
            EntryScaleName = EntryScaleName,
            DispatchGuide = NormalizedGuide(),
            Notes = WeighingObservations.Normalize(Observations) ?? "",
            WeighingType = SelectedWeighingType,
            MovementType = MovementType,
            ErpDocumentRef = ShowErpDocument ? NormalizedErpRef() : null
        };
        if (!ApplyProductLines(_currentRecord, netKg: null))
        {
            _currentRecord = null;
            return;
        }
        ApplyMopCheck(_currentRecord, axleWeights);

        try
        {
            _currentRecord = await _dataService.CreateAsync(_currentRecord);
        }
        catch (Exception ex)
        {
            // No quedó guardado: no se da paso al vehículo y el operador ve qué hacer.
            _currentRecord = null;
            AppLog.Error("Base de datos", "No se pudo guardar la pesada de entrada", ex);
            ShowWarning($"No se guardó la entrada: {ex.Message}");
            return;
        }

        ClearAxleWeighing();
        EntryWeightText = WeightFormat.FormatKg(grossWeight, scale.WeightDecimals);
        IsWeighingIn = true;
        StatusMessage = $"1ª pesada de {_currentRecord.WeighingTypeText.ToLowerInvariant()}: {_currentRecord.TicketNumber}" + MopSuffix(_currentRecord);
        if (_currentRecord.IsOverweight) ShowWarning(StatusMessage);

        // El pesaje ya está guardado: recién ahora se da paso al vehículo
        if (AccessAutomation != null)
        {
            await AccessAutomation.NotifyWeighingSavedAsync(WeighingStage.Entry, EntryScaleName);
            if (AccessAutomation.State == AccessFlowState.Fault)
                StatusMessage += $" · {AccessAutomation.StateText}";
        }

        await LoadActiveWeighingsAsync();
        WeakReferenceMessenger.Default.Send(new WeighingDataChangedMessage());

        _ = CaptureAndSavePhotosAsync(_currentRecord, PhotoStage.Entry);
    }

    // ── Weigh-out ──────────────────────────────────────────

    private async Task CompleteWeighOutAsync()
    {
        try
        {
            WeighingRecord? record = null;

            if (SelectedRecord != null)
                record = SelectedRecord;
            else if (!string.IsNullOrWhiteSpace(LicensePlate))
                record = await _dataService.GetActiveByPlateAsync(LicensePlate.Trim().ToUpper());

            if (record == null)
            {
                StatusMessage = "Seleccione un registro activo de la lista";
                return;
            }

            var scale = _scaleManager.GetByName(ExitScaleName);
            if (scale == null || !scale.IsConnected)
            {
                StatusMessage = $"Báscula {ExitScaleName} no disponible";
                return;
            }
            if (!CheckProductLinesBeforeWeighing())
                return;

            var stableWeight = await WaitForStableWeightAsync(scale);
            if (stableWeight is null)
                return;
            var tareWeight = stableWeight.Value;
            if (!TryFinishAxleWeighing(tareWeight, out var axleWeights))
                return;

            // Carga mixta: el último producto se lleva el resto del neto. Si no cuadra, no se guarda nada.
            record.WeightDecimals = Math.Max(record.WeightDecimals, scale.WeightDecimals);
            if (!ApplyProductLines(record, Math.Abs(record.GrossWeight - tareWeight)))
                return;

            if (Math.Abs(record.GrossWeight - tareWeight) < 0.001m)
            {
                StatusMessage = "Advertencia: la 2ª pesada es igual a la 1ª. "
                    + "Verifique que el vehículo se haya cargado o descargado.";
            }

            record.WeighOutTime = DateTime.Now;
            record.TareWeight = tareWeight;
            record.WeightDecimals = Math.Max(record.WeightDecimals, scale.WeightDecimals);
            record.ExitScaleName = ExitScaleName;
            record.IsExitWeightManual = false;
            record.NetWeight = Math.Abs(record.GrossWeight - record.TareWeight);
            record.Status = WeighingStatus.Completed;
            // En despacho la guía suele conocerse a la salida: se completa si se escribió ahora.
            if (NormalizedGuide() is { } guide) record.DispatchGuide = guide;
            // Lo escrito en la 2ª pesada se suma a lo de la 1ª, sin borrar lo ya guardado.
            record.Notes = WeighingObservations.Merge(record.Notes, Observations);
            // El movimiento lo da el tipo con que se abrió; el documento SAP puede completarse ahora
            // (p. ej. el pedido se conoce al cargar).
            record.MovementType = WeighingTypes.Movement(record.WeighingType);
            if (ShowErpDocument && NormalizedErpRef() is { } erpRef) record.ErpDocumentRef = erpRef;
            ApplyMopCheck(record, axleWeights);

            await _dataService.UpdateAsync(record);

            ExitWeightText = WeightFormat.FormatKg(tareWeight, scale.WeightDecimals);
            _exitCaptured = true;

            NewWeighing();
            StatusMessage = $"{record.WeighingTypeText} completado: {record.TicketNumber} · neto {WeightFormat.FormatKg(record.NetWeight, record.WeightDecimals)}"
                            + MopSuffix(record);
            if (Sap?.IsActive == true && record.MovementType != MovementType.None)
                await Sap.OnWeighingCompletedAsync(record.Id);
            if (record.IsOverweight) ShowWarning(StatusMessage);

            if (AccessAutomation != null)
            {
                await AccessAutomation.NotifyWeighingSavedAsync(WeighingStage.Exit, record.ExitScaleName ?? ExitScaleName);
                if (AccessAutomation.State == AccessFlowState.Fault)
                    StatusMessage += $" · {AccessAutomation.StateText}";
            }
            await LoadActiveWeighingsAsync();
            WeakReferenceMessenger.Default.Send(new WeighingDataChangedMessage());

            _ = CaptureAndSavePhotosAsync(record, PhotoStage.Exit);
        }
        catch (Exception ex)
        {
            AppLog.Error("Pesaje", "No se pudo completar la pesada de salida", ex);
            StatusMessage = $"Error al finalizar: {ex.Message}";
        }
    }

    // ── Helpers ────────────────────────────────────────────

    [RelayCommand]
    private void NewWeighing()
    {
        LicensePlate = "";
        DispatchGuide = "";
        Observations = "";
        ErpDocumentRef = "";
        PlateCountry = "CL";
        OperatorName = _sessionOperatorName;
        DriverName = "";
        SelectedProduct = null;
        SelectedCompany = null;
        _currentRecord = null;
        IsWeighingIn = false;
        SelectedRecord = null;
        _exitCaptured = false;
        SelectedRodado = null;
        ClearAxleWeighing();
        ClearProductLines();

        var entryScale = _scaleManager.GetByName(EntryScaleName);
        var exitScale = _scaleManager.GetByName(ExitScaleName);

        EntryWeightText = entryScale != null ? WeightFormat.FormatKg(entryScale.CurrentWeight, entryScale.WeightDecimals) : "0 kg";
        ExitWeightText = exitScale != null ? WeightFormat.FormatKg(exitScale.CurrentWeight, exitScale.WeightDecimals) : "0 kg";

        StatusMessage = "Listo";
    }

    public void SetPhotoSources(ICameraService? cameraService, IDvrService? dvrService)
    {
        _photoCapture = new PhotoCaptureService(cameraService, dvrService);
    }

    // Se ejecuta en segundo plano para no demorar al operador. Lo que falle se informa en la barra de estado
    // y en el registro de errores (Configuración > Cámaras > Ver registro de errores); nunca se calla.
    private async Task CaptureAndSavePhotosAsync(WeighingRecord record, PhotoStage stage)
    {
        var stageName = stage == PhotoStage.Exit ? "salida" : "entrada";
        try
        {
            if (_photoCapture == null) return;

            var when = stage == PhotoStage.Exit ? record.WeighOutTime ?? DateTime.Now : record.WeighInTime;
            var result = await _photoCapture.CaptureAsync(record.TicketNumber, when, stage);
            if (result.SourceCount == 0) return;   // sin cámara ni DVR conectados: no hay nada que fotografiar

            if (result.SavedPaths.Count > 0)
            {
                var photos = PhotoList.Join(result.SavedPaths);
                await _dataService.SetPhotosAsync(record.Id, stage == PhotoStage.Exit, photos);
                if (stage == PhotoStage.Exit) record.PhotoPathExit = photos;
                else record.PhotoPath = photos;
                WeakReferenceMessenger.Default.Send(new WeighingDataChangedMessage());
            }

            if (result.Errors.Count == 0) return;

            foreach (var error in result.Errors)
                AppLog.Error("Fotos", $"Ticket {record.TicketNumber}, {stageName}: {error}");

            var saved = result.SavedPaths.Count;
            var summary = saved == 0
                ? $"Ticket {record.TicketNumber}: no se guardó ninguna foto de {stageName}. {result.Errors[0]}"
                : $"Ticket {record.TicketNumber}: se guardaron {saved} de {result.SourceCount} fotos de {stageName}. {result.Errors[0]}";
            if (result.Errors.Count > 1) summary += $" (y {result.Errors.Count - 1} más en el registro de errores)";
            RunOnUi(() => StatusMessage = summary);
        }
        catch (Exception ex)
        {
            AppLog.Error("Fotos", $"Ticket {record.TicketNumber}, {stageName}: no se pudieron asociar las fotos al pesaje", ex);
            RunOnUi(() => StatusMessage = $"Ticket {record.TicketNumber}: error al guardar las fotos de {stageName}: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task RefreshCatalogsAsync()
    {
        await LoadCatalogsAsync();
        await LoadDriversAsync();
        await LoadMopAsync();
    }

    private async Task LoadCatalogsAsync()
    {
        var products = await _dataService.GetProductsAsync();
        RunOnUi(() =>
        {
            Products.Clear();
            foreach (var p in products) Products.Add(p);
        });

        var companies = await _dataService.GetCompaniesAsync();
        RunOnUi(() =>
        {
            Companies.Clear();
            foreach (var c in companies) Companies.Add(c);
        });
    }

    private async Task LoadDriversAsync()
    {
        var items = await _dataService.GetDriversAsync();
        RunOnUi(() =>
        {
            AllDrivers.Clear();
            foreach (var d in items) AllDrivers.Add(d);
            DriversView.Refresh();
        });
    }

    private async Task LoadActiveWeighingsAsync()
    {
        var records = await _dataService.GetTodayAsync();
        RunOnUi(() =>
        {
            ActiveWeighings.Clear();
            foreach (var w in records) ActiveWeighings.Add(w);
        });
        await RefreshInPlantAsync();
    }

    private string? NormalizedGuide()
    {
        var guide = DispatchGuide.Trim();
        return guide.Length == 0 ? null : guide.Length > 30 ? guide[..30] : guide;
    }
}
