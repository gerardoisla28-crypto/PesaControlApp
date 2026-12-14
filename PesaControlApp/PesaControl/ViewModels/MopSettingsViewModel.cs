using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Data;

namespace PesaControl.UI.ViewModels;

public partial class AxleGroupRow : ObservableObject
{
    [ObservableProperty] private string _code = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private decimal _limitKg;
    [ObservableProperty] private decimal _toleranceKg;
}

public partial class RodadoRow : ObservableObject
{
    [ObservableProperty] private string _code = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _groups = "";
    [ObservableProperty] private string _legalMaxText = "";
}

/// <summary>
/// Configuración › Ejes y MOP: tabla de grupos de eje con su límite y tolerancia, peso total máximo
/// y la lista de rodados (clasificación MOP) que se eligen en Pesaje. Se guarda por puesto.
/// </summary>
public partial class MopSettingsViewModel : ObservableObject
{
    private readonly DatabaseService _db;
    private readonly WeighingViewModel? _weighingVm;

    public ObservableCollection<AxleGroupRow> Groups { get; } = [];
    public ObservableCollection<RodadoRow> Rodados { get; } = [];

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private decimal _maxGrossKg = 45_000m;
    [ObservableProperty] private decimal _maxGrossToleranceKg;
    [ObservableProperty] private string _message = "";

    public MopSettingsViewModel(DatabaseService db, WeighingViewModel? weighingVm)
    {
        _db = db;
        _weighingVm = weighingVm;
        Groups.CollectionChanged += OnRowsChanged;
        Rodados.CollectionChanged += OnRowsChanged;
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        try
        {
            Apply(await _db.GetMopSettingsAsync());
            Message = "";
        }
        catch (Exception ex)
        {
            Message = $"No se pudo cargar: {ex.Message}";
        }
    }

    [RelayCommand]
    private void RestoreDefaults()
    {
        var enabled = Enabled;
        Apply(MopSettings.CreateDefault());
        Enabled = enabled;
        Message = "Se cargó la tabla de fábrica. Revise y pulse Guardar para aplicarla.";
    }

    [RelayCommand]
    private void AddGroup() => Groups.Add(new AxleGroupRow());

    [RelayCommand]
    private void RemoveGroup(AxleGroupRow? row)
    {
        if (row is not null) Groups.Remove(row);
    }

    [RelayCommand]
    private void AddRodado() => Rodados.Add(new RodadoRow());

    [RelayCommand]
    private void RemoveRodado(RodadoRow? row)
    {
        if (row is not null) Rodados.Remove(row);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var settings = Build();

        var error = Validate(settings);
        if (error is not null)
        {
            Message = error;
            return;
        }

        try
        {
            await _db.SaveMopSettingsAsync(settings);
            Message = settings.Enabled
                ? "Guardado. Pesaje ya muestra la clasificación MOP."
                : "Guardado. El control por eje está apagado: Pesaje no lo muestra.";
            if (_weighingVm is not null) await _weighingVm.RefreshCatalogsCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            Message = $"No se pudo guardar: {ex.Message}";
            AppLog.Error("MOP", "Guardar reglas de peso por eje", ex);
        }
    }

    private static string? Validate(MopSettings s)
    {
        if (s.MaxGrossKg < 0 || s.MaxGrossToleranceKg < 0) return "El peso total máximo y su tolerancia no pueden ser negativos.";
        foreach (var g in s.Groups)
        {
            if (string.IsNullOrWhiteSpace(g.Code)) return "Cada grupo de eje necesita una sigla (por ejemplo 2RD).";
            if (g.LimitKg <= 0) return $"El grupo {g.Code} necesita un límite mayor que 0 kg.";
            if (g.ToleranceKg < 0) return $"La tolerancia del grupo {g.Code} no puede ser negativa.";
        }
        var repeated = s.Groups.GroupBy(g => g.Code).FirstOrDefault(x => x.Count() > 1);
        if (repeated is not null) return $"La sigla {repeated.Key} está repetida.";
        if (s.Rodados.Any(r => string.IsNullOrWhiteSpace(r.Groups))) return "Cada rodado necesita sus grupos de ejes (por ejemplo RS 2RD 3RD).";
        if (s.Rodados.Any(r => string.IsNullOrWhiteSpace(r.Code) && string.IsNullOrWhiteSpace(r.Name))) return "Cada rodado necesita un código MOP o un nombre.";
        return null;
    }

    private MopSettings Build() => new()
    {
        Enabled = Enabled,
        MaxGrossKg = MaxGrossKg,
        MaxGrossToleranceKg = MaxGrossToleranceKg,
        Groups = Groups.Select(g => new AxleGroupRule
        {
            Code = g.Code.Trim().ToUpperInvariant(),
            Description = g.Description.Trim(),
            LimitKg = g.LimitKg,
            ToleranceKg = g.ToleranceKg
        }).ToList(),
        Rodados = Rodados.Select(r => new RodadoConfig
        {
            Code = r.Code.Trim(),
            Name = r.Name.Trim(),
            Groups = string.Join(" ", MopCalculator.ParseGroups(r.Groups))
        }).ToList()
    };

    private void Apply(MopSettings s)
    {
        Enabled = s.Enabled;
        MaxGrossKg = s.MaxGrossKg;
        MaxGrossToleranceKg = s.MaxGrossToleranceKg;
        Groups.Clear();
        foreach (var g in s.Groups)
            Groups.Add(new AxleGroupRow { Code = g.Code, Description = g.Description, LimitKg = g.LimitKg, ToleranceKg = g.ToleranceKg });
        Rodados.Clear();
        foreach (var r in s.Rodados)
            Rodados.Add(new RodadoRow { Code = r.Code, Name = r.Name, Groups = r.Groups });
        Recalculate();
    }

    // El máximo legal de cada rodado se recalcula al editar cualquier celda.
    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var item in e.NewItems?.OfType<INotifyPropertyChanged>() ?? [])
            item.PropertyChanged += OnRowPropertyChanged;
        foreach (var item in e.OldItems?.OfType<INotifyPropertyChanged>() ?? [])
            item.PropertyChanged -= OnRowPropertyChanged;
        Recalculate();
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(RodadoRow.LegalMaxText)) Recalculate();
    }

    partial void OnMaxGrossKgChanged(decimal value) => Recalculate();
    partial void OnMaxGrossToleranceKgChanged(decimal value) => Recalculate();

    private void Recalculate()
    {
        var settings = Build();
        foreach (var row in Rodados)
        {
            var limit = MopCalculator.Evaluate(settings, row.Groups);
            row.LegalMaxText = limit.Groups.Count == 0 ? ""
                : !limit.IsComplete ? $"Falta: {string.Join(", ", limit.UnknownCodes)}"
                : MopCalculator.FormatKg(limit.LegalMaxKg);
        }
    }
}
