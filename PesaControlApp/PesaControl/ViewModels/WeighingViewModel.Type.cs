using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using PesaControl.UI.Services;
using PesaControl.Core.Models;
using PesaControl.Core.Services;

namespace PesaControl.UI.ViewModels;

/// <summary>
/// Tipo de pesaje (recepción, despacho, servicio, prueba) y el botón único «Registrar pesada».
/// La 1ª y la 2ª pesada de un camión se unen por la patente: si la patente tiene un pesaje abierto,
/// la pesada que se registra es la 2ª y se usa el tipo con que se abrió.
/// </summary>
public partial class WeighingViewModel
{
    // El tipo elegido se mantiene entre pesajes: un puesto suele hacer casi siempre el mismo.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReceptionType), nameof(IsDispatchType), nameof(IsServiceType), nameof(IsTestType))]
    [NotifyPropertyChangedFor(nameof(MovementType), nameof(ErpDocumentLabel), nameof(ShowErpDocument), nameof(IsSapMovementType))]
    [NotifyPropertyChangedFor(nameof(IsSinglePassSelected), nameof(FirstWeightLabel), nameof(SecondWeightLabel))]
    [NotifyPropertyChangedFor(nameof(RegisterButtonText), nameof(WeighingTypeHint))]
    private WeighingType _selectedWeighingType = WeighingType.Reception;

    /// <summary>Servicio con tara: dos pesadas (entra cargado, sale vacío). Sin marcar, una sola pesada.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSinglePassSelected), nameof(FirstWeightLabel), nameof(SecondWeightLabel))]
    [NotifyPropertyChangedFor(nameof(RegisterButtonText), nameof(WeighingTypeHint))]
    private bool _serviceWithTare;

    // Cambia cuál es la pesada con carga: lo tomado por ejes podría ser de la otra.
    partial void OnSelectedWeighingTypeChanged(WeighingType value) => ClearAxleWeighing();
    partial void OnServiceWithTareChanged(bool value) => ClearAxleWeighing();

    public bool IsReceptionType { get => SelectedWeighingType == WeighingType.Reception; set { if (value) SetTypeFromUi(WeighingType.Reception); } }
    public bool IsDispatchType { get => SelectedWeighingType == WeighingType.Dispatch; set { if (value) SetTypeFromUi(WeighingType.Dispatch); } }
    public bool IsServiceType { get => SelectedWeighingType == WeighingType.Service; set { if (value) SetTypeFromUi(WeighingType.Service); } }
    public bool IsTestType { get => SelectedWeighingType == WeighingType.Test; set { if (value) SetTypeFromUi(WeighingType.Test); } }

    /// <summary>Con la 1ª pesada ya hecha el tipo no se cambia: lo fija el pesaje abierto.</summary>
    private void SetTypeFromUi(WeighingType type)
    {
        if (IsWeighingIn) { OnPropertyChanged(string.Empty); return; }
        SelectedWeighingType = type;
    }

    /// <summary>Movimiento que se envía al ERP: recepción o despacho; servicio y prueba no se envían.</summary>
    public MovementType MovementType => WeighingTypes.Movement(SelectedWeighingType);

    /// <summary>Recepción o despacho: los tipos que van a SAP (la vista además exige el módulo activo).</summary>
    public bool IsSapMovementType => MovementType != MovementType.None;

    /// <summary>El tipo solo se elige antes de la 1ª pesada.</summary>
    public bool CanChooseType => !IsWeighingIn;

    public bool ShowErpDocument => Sap?.IsActive == true && MovementType != MovementType.None;

    public bool IsSinglePassSelected => SelectedWeighingType == WeighingType.Test
        || (SelectedWeighingType == WeighingType.Service && !ServiceWithTare);

    private bool LoadedOnSecond => WeighingTypes.LoadedOnSecondPass(SelectedWeighingType);

    public string FirstWeightLabel => IsSinglePassSelected ? "Peso"
        : LoadedOnSecond ? "1ª pesada · tara (entra vacío)" : "1ª pesada · bruto (entra cargado)";

    public string SecondWeightLabel => LoadedOnSecond ? "2ª pesada · bruto (sale cargado)" : "2ª pesada · tara (sale vacío)";

    public string RegisterButtonText => IsSinglePassSelected ? "▶  Registrar pesada"
        : IsWeighingIn ? "■  Registrar 2ª pesada" : "▶  Registrar 1ª pesada";

    public string WeighingTypeHint => SelectedWeighingType switch
    {
        WeighingType.Dispatch => "Sale material: entra vacío y sale cargado. Los ejes se controlan en la 2ª pesada.",
        WeighingType.Service => ServiceWithTare
            ? "Pesaje a terceros con tara: entra cargado y sale vacío. No va al ERP."
            : "Pesaje a terceros: una sola pesada con el peso total. No va al ERP.",
        WeighingType.Test => "Prueba de la báscula: una pesada, no va al ERP ni a los reportes y el ticket dice PRUEBA.",
        _ => "Entra material: entra cargado y sale vacío. Los ejes se controlan en la 1ª pesada."
    };

    partial void OnIsWeighingInChanged(bool value)
    {
        OnPropertyChanged(nameof(RegisterButtonText));
        OnPropertyChanged(nameof(CanChooseType));
        RefreshAxles();
    }

    /// <summary>Báscula de la pasada que toca: la de entrada para la 1ª (o pesada única), la de salida para la 2ª.</summary>
    private string CurrentPassScaleName => IsWeighingIn ? ExitScaleName : EntryScaleName;

    [RelayCommand(CanExecute = nameof(CanRegisterWeight))]
    private async Task RegisterWeighingAsync()
    {
        if (IsWeighingIn || SelectedRecord is { Status: WeighingStatus.WeighingIn })
        {
            await CompleteWeighOutAsync();
            return;
        }

        if (string.IsNullOrWhiteSpace(LicensePlate))
        {
            StatusMessage = "Complete la patente";
            return;
        }

        // ¿La patente ya tiene un pesaje abierto? Entonces esta es su 2ª pesada.
        var open = await _dataService.GetActiveByPlateAsync(LicensePlate.Trim().ToUpper());
        if (open != null)
        {
            // Al elegir el pesaje abierto se cargan sus datos: lo que el operador ya escribió
            // para esta 2ª pesada (guía, observaciones) no se pierde.
            var typedGuide = DispatchGuide;
            var typedObservations = Observations;
            SelectedRecord = open;
            if (!string.IsNullOrWhiteSpace(typedGuide)) DispatchGuide = typedGuide;
            Observations = WeighingObservations.Merge(Observations, typedObservations);
            await CompleteWeighOutAsync();
            return;
        }

        if (IsSinglePassSelected)
            await RegisterSinglePassAsync();
        else
            await StartWeighInAsync();
    }

    /// <summary>Prueba o servicio sin tara: se registra un solo peso y el pesaje queda cerrado.</summary>
    private async Task RegisterSinglePassAsync()
    {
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
        var weight = stableWeight.Value;
        if (!TryFinishAxleWeighing(weight, out var axleWeights))
            return;

        var now = DateTime.Now;
        var record = new WeighingRecord
        {
            WeighingType = SelectedWeighingType,
            IsSinglePass = true,
            WeighInTime = now,
            WeighOutTime = now,
            LicensePlate = LicensePlate.Trim().ToUpper(),
            PlateCountry = PlateCountry,
            OperatorName = (string.IsNullOrWhiteSpace(_sessionOperatorName) ? OperatorName : _sessionOperatorName).Trim(),
            DriverName = DriverName.Trim(),
            ProductId = SelectedProduct?.Id,
            CompanyId = SelectedCompany?.Id,
            Status = WeighingStatus.Completed,
            GrossWeight = weight,
            NetWeight = weight,
            WeightDecimals = scale.WeightDecimals,
            EntryScaleName = EntryScaleName,
            ExitScaleName = EntryScaleName,
            DispatchGuide = NormalizedGuide(),
            Notes = WeighingObservations.Normalize(Observations) ?? "",
            MovementType = MovementType.None
        };
        if (!ApplyProductLines(record, weight))
            return;
        ApplyMopCheck(record, axleWeights);

        try
        {
            record = await _dataService.CreateAsync(record);
        }
        catch (Exception ex)
        {
            AppLog.Error("Base de datos", "No se pudo guardar la pesada", ex);
            ShowWarning($"No se guardó la pesada: {ex.Message}");
            return;
        }

        NewWeighing();
        EntryWeightText = WeightFormat.FormatKg(weight, scale.WeightDecimals);
        StatusMessage = $"{record.WeighingTypeText} registrado: {record.TicketNumber} · {WeightFormat.FormatKg(weight, scale.WeightDecimals)}"
                        + MopSuffix(record);
        if (record.IsOverweight) ShowWarning(StatusMessage);

        if (AccessAutomation != null)
        {
            await AccessAutomation.NotifyWeighingSavedAsync(WeighingStage.Exit, EntryScaleName);
            if (AccessAutomation.State == AccessFlowState.Fault)
                StatusMessage += $" · {AccessAutomation.StateText}";
        }

        await LoadActiveWeighingsAsync();
        WeakReferenceMessenger.Default.Send(new WeighingDataChangedMessage());

        _ = CaptureAndSavePhotosAsync(record, PhotoStage.Entry);
    }
}
