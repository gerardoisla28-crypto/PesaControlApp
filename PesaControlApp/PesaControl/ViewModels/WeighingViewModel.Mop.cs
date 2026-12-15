using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PesaControl.Core.Models;
using PesaControl.Core.Services;

namespace PesaControl.UI.ViewModels;

/// <summary>Sigla de un grupo de ejes con su máximo, para el esquema del rodado en Pesaje.</summary>
public sealed record AxleChip(string Code, string LimitText, bool Known);

/// <summary>
/// Control de peso por eje (D.S. MOP 158) en Pesaje. Con una báscula de plataforma completa solo se puede
/// comparar el peso total con el máximo legal del rodado: el pesaje se guarda igual y queda marcado
/// "fuera de norma" con el exceso en kg (no se maquilla ni se bloquea).
/// </summary>
public partial class WeighingViewModel
{
    private MopSettings _mop = MopSettings.CreateDefault();
    private MopLimit? _mopLimit;

    [ObservableProperty] private bool _isMopEnabled;
    public ObservableCollection<RodadoConfig> Rodados { get; } = [];
    public ObservableCollection<AxleChip> AxleChips { get; } = [];
    [ObservableProperty] private RodadoConfig? _selectedRodado;
    [ObservableProperty] private string _legalMaxText = "";
    [ObservableProperty] private string _mopCheckText = "";
    [ObservableProperty] private bool _isMopOverweight;

    private async Task LoadMopAsync()
    {
        if (_dbService is null) return;
        try
        {
            var settings = await _dbService.GetMopSettingsAsync();
            RunOnUi(() =>
            {
                _mop = settings;
                IsMopEnabled = settings.Enabled;
                var selectedCode = SelectedRodado?.Code;
                Rodados.Clear();
                foreach (var r in settings.Rodados) Rodados.Add(r);
                SelectedRodado = Rodados.FirstOrDefault(r => r.Code == selectedCode && selectedCode != null);
                UpdateMopLimit();
            });
        }
        catch (Exception ex)
        {
            AppLog.Error("MOP", "No se pudieron cargar las reglas de peso por eje", ex);
        }
    }

    partial void OnSelectedRodadoChanged(RodadoConfig? value) => UpdateMopLimit();

    private void UpdateMopLimit()
    {
        AxleChips.Clear();
        if (!IsMopEnabled || SelectedRodado is null)
        {
            _mopLimit = null;
            LegalMaxText = "";
            MopCheckText = "";
            IsMopOverweight = false;
            return;
        }

        _mopLimit = MopCalculator.Evaluate(_mop, SelectedRodado.Groups);
        foreach (var g in _mopLimit.Groups)
            AxleChips.Add(new AxleChip(g.Code, g.Known ? MopCalculator.FormatKg(g.LimitKg) : "sin límite", g.Known));

        LegalMaxText = _mopLimit.LegalMaxKg < _mopLimit.SumOfGroupsKg
            ? $"Máximo legal {MopCalculator.FormatKg(_mopLimit.LegalMaxKg)} (tope de peso total)"
            : $"Máximo legal {MopCalculator.FormatKg(_mopLimit.LegalMaxKg)} (suma de conjuntos)";
        if (!_mopLimit.IsComplete)
            LegalMaxText += $" · falta el límite de {string.Join(", ", _mopLimit.UnknownCodes)} en Configuración › Ejes y MOP";

        UpdateMopCheck();
    }

    /// <summary>
    /// Compara con el máximo legal el peso de la pasada en curso (o el mayor ya registrado). El camión va cargado
    /// en la 1ª pesada de una recepción y en la 2ª de un despacho: se toma siempre el mayor de los dos.
    /// </summary>
    private void UpdateMopCheck()
    {
        if (_mopLimit is null) return;

        var scale = _scaleManager.GetByName(CurrentPassScaleName);
        var gross = Math.Max(scale?.CurrentWeight ?? 0m, _currentRecord?.GrossWeight ?? 0m);
        var excess = _mopLimit.ExcessKg(gross);
        IsMopOverweight = excess > 0;
        MopCheckText = gross <= 0 ? ""
            : excess > 0 ? $"FUERA DE NORMA: excede {MopCalculator.FormatKg(excess)}"
            : $"En norma: quedan {MopCalculator.FormatKg(_mopLimit.LegalMaxKg - gross)}";
    }

    /// <summary>Anota en el pesaje el rodado y el resultado del control con el mayor peso registrado.</summary>
    private void ApplyMopCheck(WeighingRecord record)
    {
        if (_mopLimit is null || SelectedRodado is null)
        {
            // Si se eligió al entrar, se conserva y se vuelve a calcular con el peso de salida.
            if (record.LegalMaxKg is { } legal)
                record.OverweightKg = Math.Max(0m, Math.Max(record.GrossWeight, record.TareWeight) - legal);
            return;
        }

        record.MopCode = string.IsNullOrWhiteSpace(SelectedRodado.Code) ? null : SelectedRodado.Code.Trim();
        record.AxleGroups = string.Join(" ", MopCalculator.ParseGroups(SelectedRodado.Groups));
        record.LegalMaxKg = _mopLimit.LegalMaxKg;
        record.OverweightKg = _mopLimit.ExcessKg(Math.Max(record.GrossWeight, record.TareWeight));
        record.AxleGroupLimits = MopCalculator.FormatGroupLimits(_mopLimit);
    }

    private string MopSuffix(WeighingRecord record)
        => record.IsOverweight
            ? $" · FUERA DE NORMA: excede {MopCalculator.FormatKg(record.OverweightKg!.Value)} el máximo legal de {MopCalculator.FormatKg(record.LegalMaxKg!.Value)}"
            : "";
}
