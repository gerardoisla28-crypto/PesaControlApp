using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Models;
using PesaControl.Core.Services;

namespace PesaControl.UI.ViewModels;

/// <summary>
/// Pesaje por ejes con el camión detenido: el operador hace subir un conjunto, lo detiene y toma el peso; la app
/// resta la lectura anterior (<see cref="StaticAxleWeighing"/>). Es opcional y solo se ofrece en la pesada en que
/// el camión va cargado. Al registrar esa pesada, los pesos por conjunto quedan guardados en el pesaje.
/// </summary>
public partial class WeighingViewModel
{
    private StaticAxleWeighing? _axles;

    /// <summary>Qué debe hacer el operador ahora.</summary>
    [ObservableProperty] private string _axleHint = "";
    [ObservableProperty] private string _captureAxleText = "";

    /// <summary>En esta pesada el camión va cargado: la única en que tiene sentido controlar los ejes.</summary>
    private bool IsLoadedPass => IsSinglePassSelected || LoadedOnSecond == IsWeighingIn;

    /// <summary>Hay un tipo de camión elegido con todos sus límites y toca la pesada con carga.</summary>
    public bool CanWeighAxles => _mopLimit is { IsComplete: true } && IsLoadedPass;

    public bool IsAxleWeighingStarted => _axles?.IsStarted == true;

    /// <summary>El tipo de camión no se cambia con pesos por eje tomados: dejarían de corresponder.</summary>
    public bool CanChooseRodado => !IsAxleWeighingStarted && string.IsNullOrEmpty(_currentRecord?.AxleGroupWeights);

    private bool CanCaptureAxle() => !IsWaitingForStableWeight && CanWeighAxles && _axles?.IsComplete != true;
    private bool CanUndoAxle() => !IsWaitingForStableWeight && IsAxleWeighingStarted;

    [RelayCommand(CanExecute = nameof(CanCaptureAxle))]
    private async Task CaptureAxleAsync()
    {
        if (_mopLimit is null) return;
        var scale = _scaleManager.GetByName(CurrentPassScaleName);
        if (scale == null || !scale.IsConnected)
        {
            ShowWarning($"Báscula {CurrentPassScaleName} no disponible");
            return;
        }

        var axles = _axles ??= new StaticAxleWeighing(_mopLimit.Groups.Select(g => g.Code));
        var stable = await WaitForStableWeightAsync(scale);
        // Mientras se esperaba pudo cambiar el tipo de camión o limpiarse el formulario.
        if (stable is null || !ReferenceEquals(axles, _axles)) return;

        var index = axles.NextIndex;
        if (axles.Capture(stable.Value) is { } problem)
        {
            ShowWarning(problem);
            return;
        }

        RefreshAxles();
        StatusMessage = $"Conjunto {index + 1} ({axles.Groups[index!.Value]}): "
                        + WeightFormat.FormatKg(axles.GroupKg(index.Value)!.Value, scale.WeightDecimals);
        if (AxleExcessKg(index.Value) is > 0 and var excess)
            ShowWarning($"{StatusMessage} · excede {MopCalculator.FormatKg(excess)}");
    }

    /// <summary>Quita la última lectura, para repetir ese conjunto.</summary>
    [RelayCommand(CanExecute = nameof(CanUndoAxle))]
    private void UndoAxle()
    {
        _axles?.UndoLast();
        RefreshAxles();
    }

    /// <summary>Quita todos los pesos por eje: la pesada se registra solo con el total, o se empieza de nuevo.</summary>
    [RelayCommand(CanExecute = nameof(CanUndoAxle))]
    private void ClearAxles() => ClearAxleWeighing();

    private void ClearAxleWeighing()
    {
        _axles = null;
        RefreshAxles();
    }

    private decimal AxleExcessKg(int index)
        => _axles?.GroupKg(index) is { } kg && _mopLimit is { } limit && index < limit.Groups.Count
            ? Math.Max(0m, kg - limit.Groups[index].AllowedKg)
            : 0m;

    /// <summary>Si el camión se fue sin registrar, sus pesos por eje no deben quedar para el siguiente.</summary>
    private void ObserveAxleWeighing(ScaleInstance scale)
    {
        if (_axles is null || IsWaitingForStableWeight || !scale.HasFreshStableWeight) return;
        if (!_axles.HasTruckLeft(scale.CurrentWeight)) return;
        ClearAxleWeighing();
        ShowWarning("El camión salió de la báscula: se quitaron los pesos por eje que no se habían registrado.");
    }

    /// <summary>
    /// Pesos por conjunto que corresponden a la pesada que se va a registrar (null si no se pesó por ejes).
    /// Devuelve false y avisa si están incompletos o no cuadran con el total: entonces no se guarda nada.
    /// </summary>
    private bool TryFinishAxleWeighing(decimal totalKg, out string? weights)
    {
        weights = null;
        if (_axles is not { IsStarted: true } axles) return true;

        if (axles.Finish(totalKg, out var groups) is { } problem)
        {
            ShowWarning("No se registró la pesada: " + problem);
            return false;
        }
        weights = MopCalculator.FormatGroupWeights(groups);
        return true;
    }

    /// <summary>Rehace el esquema del rodado: máximo de cada conjunto, su peso si ya se tomó, y cuál sigue.</summary>
    private void RefreshAxles()
    {
        AxleChips.Clear();
        if (_mopLimit is not null)
        {
            // Sin pesaje por ejes en curso se muestran los pesos ya guardados del camión cargado en el formulario.
            var saved = IsAxleWeighingStarted ? [] : _currentRecord?.AxleGroupChecks ?? [];
            var next = CanWeighAxles && saved.Count == 0 ? (_axles is null ? 0 : _axles.NextIndex) : null;

            for (var i = 0; i < _mopLimit.Groups.Count; i++)
            {
                var g = _mopLimit.Groups[i];
                var kg = _axles?.GroupKg(i) ?? (i < saved.Count && saved[i].Code == g.Code ? saved[i].Kg : null);
                AxleChips.Add(new AxleChip(g.Code,
                    g.Known ? $"máx. {MopCalculator.FormatKg(g.AllowedKg)}" : "sin límite",
                    g.Known,
                    kg is { } w ? MopCalculator.FormatKg(w) : "—",
                    g.Known && kg > g.AllowedKg,
                    i == next));
            }
        }

        if (_mopLimit is not { IsComplete: true })
            AxleHint = "";
        else if (!IsLoadedPass)
            // En recepción (2ª pesada) el camión ya sale vacío: no hay nada que controlar.
            AxleHint = IsWeighingIn ? ""
                : "Los ejes se pesan en la 2ª pesada, con el camión cargado: ábralo entonces desde Camiones en planta.";
        else if (_axles?.IsComplete == true)
            AxleHint = "Conjuntos listos. Con el camión completo y detenido, registre la pesada.";
        else
        {
            var index = _axles?.NextIndex ?? 0;
            AxleHint = $"Para pesar por ejes, haga subir solo el conjunto {index + 1} ({_mopLimit.Groups[index].Code}), detenga el camión y tome el peso.";
            if (index > 0)
                AxleHint = $"Haga subir también el conjunto {index + 1} ({_mopLimit.Groups[index].Code}), detenga el camión y tome el peso.";
            CaptureAxleText = $"⚖  Tomar peso del conjunto {index + 1}";
        }

        OnPropertyChanged(nameof(CanWeighAxles));
        OnPropertyChanged(nameof(IsAxleWeighingStarted));
        OnPropertyChanged(nameof(CanChooseRodado));
        CaptureAxleCommand.NotifyCanExecuteChanged();
        UndoAxleCommand.NotifyCanExecuteChanged();
        ClearAxlesCommand.NotifyCanExecuteChanged();
        UpdateMopCheck();
    }
}
