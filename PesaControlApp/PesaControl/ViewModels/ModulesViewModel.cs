using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Models;
using PesaControl.Data.Data;

namespace PesaControl.UI.ViewModels;

/// <summary>
/// Módulos adicionales de este puesto (cámara, barrera, semáforo), compartidos por todas las pantallas.
/// Lo apagado desaparece de Pesaje y de Configuración sin dejar huecos; al encenderlo vuelve a aparecer sin reiniciar.
/// </summary>
public partial class ModulesViewModel : ObservableObject
{
    private readonly DatabaseService _db;

    public ModulesViewModel(DatabaseService db) => _db = db;

    // Lo que usa la interfaz (lo guardado)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnyEnabled))]
    private bool _cameraEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessEnabled), nameof(AnyEnabled))]
    private bool _barrierEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessEnabled), nameof(AnyEnabled))]
    private bool _trafficLightEnabled = true;

    public bool AccessEnabled => BarrierEnabled || TrafficLightEnabled;
    public bool AnyEnabled => CameraEnabled || AccessEnabled;

    public InstalledModules Current => new(CameraEnabled, BarrierEnabled, TrafficLightEnabled);

    /// <summary>Se dispara después de guardar un cambio de módulos.</summary>
    public event EventHandler? Changed;

    public async Task LoadAsync()
    {
        var m = await _db.GetInstalledModulesAsync();
        Apply(m);
    }

    private void Apply(InstalledModules m)
    {
        CameraEnabled = m.Camera;
        BarrierEnabled = m.Barrier;
        TrafficLightEnabled = m.TrafficLight;
        EditCamera = m.Camera;
        EditBarrier = m.Barrier;
        EditTrafficLight = m.TrafficLight;
        Message = "";
    }

    // ── Edición (Configuración › Puesto) ──

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasChanges))] private bool _editCamera = true;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasChanges))] private bool _editBarrier = true;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasChanges))] private bool _editTrafficLight = true;
    [ObservableProperty] private string _message = "";

    public bool HasChanges => EditCamera != CameraEnabled || EditBarrier != BarrierEnabled || EditTrafficLight != TrafficLightEnabled;

    [RelayCommand]
    private Task SaveModulesAsync() => SaveAsync();

    public async Task<bool> SaveAsync()
    {
        var modules = new InstalledModules(EditCamera, EditBarrier, EditTrafficLight);
        try
        {
            await _db.SaveInstalledModulesAsync(modules);
        }
        catch (Exception ex)
        {
            Message = $"No se pudo guardar: {ex.Message}";
            return false;
        }

        Apply(modules);
        OnPropertyChanged(nameof(HasChanges));
        Message = "Módulos guardados";
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void DiscardEdits()
    {
        EditCamera = CameraEnabled;
        EditBarrier = BarrierEnabled;
        EditTrafficLight = TrafficLightEnabled;
        Message = "";
    }
}
