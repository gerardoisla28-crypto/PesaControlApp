using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.UI.Services;

namespace PesaControl.UI.ViewModels;

/// <summary>Un camión con la 1ª pesada hecha que espera la 2ª.</summary>
public partial class InPlantItem(WeighingRecord record) : ObservableObject
{
    public WeighingRecord Record { get; } = record;

    // Con la fecha si no entró hoy: un camión de ayer no debe parecer recién llegado.
    public string EntryText => Record.WeighInTime.Date == DateTime.Today
        ? $"Entró {Record.WeighInTime:HH:mm}"
        : $"Entró {Record.WeighInTime:dd/MM HH:mm}";

    [ObservableProperty] private string _elapsedText = "";
    [ObservableProperty] private bool _isLongStay;

    public void UpdateElapsed(DateTime now)
    {
        ElapsedText = InPlantTime.Format(Record.WeighInTime, now);
        IsLongStay = InPlantTime.IsLong(Record.WeighInTime, now);
        OnPropertyChanged(nameof(EntryText));
    }
}

/// <summary>Camiones en planta (de cualquier día) y anulación de pesajes abiertos.</summary>
public partial class WeighingViewModel
{
    public ObservableCollection<InPlantItem> InPlant { get; } = [];

    /// <summary>Relee los pesajes abiertos; el que lleva más tiempo queda primero.</summary>
    public async Task RefreshInPlantAsync()
    {
        try
        {
            var open = await _dataService.GetActiveAsync();
            RunOnUi(() =>
            {
                InPlant.Clear();
                foreach (var record in open.OrderBy(r => r.WeighInTime))
                    InPlant.Add(new InPlantItem(record));
                UpdateInPlantTimes();
            });
        }
        catch (Exception ex)
        {
            AppLog.Error("Base de datos", "No se pudo leer la lista de camiones en planta", ex);
        }
    }

    /// <summary>Actualiza cuánto lleva cada camión; lo llama la vista mientras está abierta.</summary>
    public void UpdateInPlantTimes()
    {
        var now = DateTime.Now;
        foreach (var item in InPlant) item.UpdateElapsed(now);
    }

    // Mientras se espera el peso estable no se cambia de camión ni se anula: la pesada en curso es de otro.
    /// <summary>Carga el pesaje abierto en el formulario, listo para la 2ª pesada.</summary>
    [RelayCommand(CanExecute = nameof(CanRegisterWeight))]
    private void OpenInPlant(InPlantItem? item)
    {
        if (item is null) return;
        // Se limpia antes: no deben quedar datos del camión anterior, y así también responde al mismo camión.
        NewWeighing();
        SelectedRecord = ActiveWeighings.FirstOrDefault(r => r.Id == item.Record.Id) ?? item.Record;
        StatusMessage = $"{item.Record.LicensePlate} listo para la 2ª pesada ({item.Record.TicketNumber})";
    }

    [RelayCommand(CanExecute = nameof(CanRegisterWeight))]
    private async Task CancelWeighingAsync()
    {
        if (_currentRecord is not { } record) return;

        var reason = CancelWeighingDialog.Ask(record);
        if (reason is null) return;

        try
        {
            var user = string.IsNullOrWhiteSpace(_sessionOperatorName) ? OperatorName : _sessionOperatorName;
            await _dataService.CancelAsync(record.Id, reason, user);
        }
        catch (Exception ex)
        {
            AppLog.Error("Pesaje", $"No se pudo anular el pesaje {record.TicketNumber}", ex);
            ShowWarning($"No se anuló el pesaje: {ex.Message}");
            return;
        }

        // Se limpia el formulario: si quedara cargado, «Registrar» volvería a abrir el pesaje anulado.
        NewWeighing();
        StatusMessage = $"Pesaje anulado: {record.TicketNumber} · {reason}";
        await LoadActiveWeighingsAsync();
        WeakReferenceMessenger.Default.Send(new WeighingDataChangedMessage());
    }
}
