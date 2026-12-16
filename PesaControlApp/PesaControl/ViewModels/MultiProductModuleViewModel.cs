using CommunityToolkit.Mvvm.ComponentModel;
using PesaControl.Data.Data;

namespace PesaControl.UI.ViewModels;

/// <summary>
/// Módulo «Varios productos por pesaje». Sin clave de activación: lo habilita el SuperAdmin en
/// Configuración › Varios productos (Configuración solo la ve el SuperAdmin). Viene apagado; apagado,
/// la opción no aparece en Pesaje y cada pesaje lleva un solo producto.
/// Una instancia la comparten Pesaje y la pestaña de Configuración.
/// </summary>
public partial class MultiProductModuleViewModel : ObservableObject
{
    private readonly DatabaseService _db;
    private bool _loading;

    public MultiProductModuleViewModel(DatabaseService db) => _db = db;

    /// <summary>Interruptor «Habilitar en Pesaje» (viene apagado).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    private bool _isEnabled;

    /// <summary>Módulo habilitado: Pesaje muestra la opción de carga mixta.</summary>
    public bool IsActive => IsEnabled;

    [ObservableProperty] private string _message = "";

    /// <summary>Cambió el interruptor.</summary>
    public event EventHandler? Changed;

    public async Task LoadAsync()
    {
        _loading = true;
        try { IsEnabled = await _db.GetSettingAsync(DatabaseService.MultiProductEnabledKey) == "1"; }
        finally { _loading = false; }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    partial void OnIsEnabledChanged(bool value)
    {
        Changed?.Invoke(this, EventArgs.Empty);
        if (!_loading) _ = SaveAsync(value);
    }

    private async Task SaveAsync(bool value)
    {
        try
        {
            await _db.SetSettingAsync(DatabaseService.MultiProductEnabledKey, value ? "1" : "0");
            Message = value ? "Habilitado: Pesaje muestra la casilla «Carga mixta»." : "Deshabilitado: Pesaje vuelve a un producto por pesaje.";
        }
        catch (Exception ex)
        {
            Message = $"No se pudo guardar: {ex.Message}";
        }
    }
}
