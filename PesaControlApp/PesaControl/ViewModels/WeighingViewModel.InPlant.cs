using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Services.Erp;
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
        if (_currentRecord is { } record) await CancelRecordAsync(record);
    }

    /// <summary>Saca de planta un camión sin 2ª pesada: anula su pesaje, esté o no cargado en el formulario.</summary>
    [RelayCommand(CanExecute = nameof(CanRegisterWeight))]
    private async Task RemoveFromPlantAsync(InPlantItem? item)
    {
        if (item is not null) await CancelRecordAsync(item.Record);
    }

    [RelayCommand(CanExecute = nameof(CanRegisterWeight))]
    private async Task CorrectPlateAsync(InPlantItem? item)
    {
        if (item is null) return;
        var record = item.Record;
        var oldPlate = record.LicensePlate;
        var plate = CorrectPlateDialog.Ask(record);
        if (plate is null || plate == oldPlate) return;

        WeighingRecord saved;
        try
        {
            saved = await _dataService.CorrectPlateAsync(record.Id, plate, SessionUser);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // Regla del pesaje (patente repetida, ya salió), no una falla: basta con avisar.
            ShowWarning($"No se corrigió la patente: {ex.Message}");
            await RefreshInPlantAsync();
            return;
        }
        catch (Exception ex)
        {
            AppLog.Error("Pesaje", $"No se pudo corregir la patente del pesaje {record.TicketNumber}", ex);
            ShowWarning($"No se corrigió la patente: {ex.Message}");
            return;
        }

        // El pesaje cargado en el formulario se guarda entero en la 2ª pesada: sin esto, volvería la patente anterior.
        if (IsLoadedInForm(record.Id))
        {
            foreach (var loaded in new[] { _currentRecord, SelectedRecord })
            {
                if (loaded?.Id != record.Id) continue;
                loaded.LicensePlate = saved.LicensePlate;
                loaded.Notes = saved.Notes;
            }
            LicensePlate = saved.LicensePlate;
        }
        StatusMessage = $"Patente corregida: {oldPlate} → {saved.LicensePlate} ({saved.TicketNumber})";
        await LoadActiveWeighingsAsync();
        WeakReferenceMessenger.Default.Send(new WeighingDataChangedMessage());
    }

    private string SessionUser => string.IsNullOrWhiteSpace(_sessionOperatorName) ? OperatorName : _sessionOperatorName;

    private bool IsLoadedInForm(int recordId) => _currentRecord?.Id == recordId || SelectedRecord?.Id == recordId;

    private async Task CancelRecordAsync(WeighingRecord record)
    {
        var reason = CancelWeighingDialog.Ask(record);
        if (reason is null) return;

        try
        {
            await _dataService.CancelAsync(record.Id, reason, SessionUser);
        }
        catch (Exception ex)
        {
            AppLog.Error("Pesaje", $"No se pudo anular el pesaje {record.TicketNumber}", ex);
            ShowWarning($"No se anuló el pesaje: {ex.Message}");
            return;
        }

        await NotifyErpCancelledAsync(record);

        // Se limpia el formulario: si quedara cargado, «Registrar» volvería a abrir el pesaje anulado.
        // Si está cargado otro camión, no se toca.
        if (IsLoadedInForm(record.Id)) NewWeighing();
        StatusMessage = $"Pesaje anulado: {record.TicketNumber} · {reason}";
        await LoadActiveWeighingsAsync();
        WeakReferenceMessenger.Default.Send(new WeighingDataChangedMessage());
    }

    /// <summary>
    /// Saca el pesaje de la cola de SAP o, si ya se envió, deja el aviso para anularlo allá. Va aunque el módulo
    /// esté apagado: pudo enviarse antes. Nunca lanza: la anulación ya quedó guardada.
    /// </summary>
    private async Task NotifyErpCancelledAsync(WeighingRecord record)
    {
        if (_dbService is null) return;
        try
        {
            await new ErpOutboxService(_dbService).OnCancelledAsync(record.Id);
        }
        catch (Exception ex)
        {
            AppLog.Error("ERP", $"No se pudo avisar a SAP de la anulación del pesaje {record.TicketNumber}", ex);
        }
    }
}
