using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Licensing;
using PesaControl.Data.Data;

namespace PesaControl.UI.ViewModels;

/// <summary>
/// Módulo «Varios productos por pesaje» (de pago): con clave válida, Pesaje permite cargas mixtas
/// (varias líneas de producto con sus kilos). Sin clave, cada pesaje lleva un solo producto como siempre.
/// Una instancia la comparten Pesaje y la pestaña Configuración › Varios productos.
/// </summary>
public partial class MultiProductModuleViewModel : ObservableObject
{
    private readonly DatabaseService _db;
    private readonly LicenseVerifier _verifier;

    public MultiProductModuleViewModel(DatabaseService db, LicenseVerifier? verifier = null)
    {
        _db = db;
        _verifier = verifier ?? LicenseVerifier.Default;
        MachineCode = MachineIdentity.Current;
    }

    /// <summary>Código de este equipo que el cliente envía para recibir su clave.</summary>
    public string MachineCode { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(LicenseText))]
    private LicenseCheck _license = new(LicenseState.Missing, null);

    /// <summary>Clave válida para este equipo: Pesaje muestra la opción de carga mixta.</summary>
    public bool IsActive => License.IsValid;

    public string LicenseText => License.Describe();

    /// <summary>Cambió la activación.</summary>
    public event EventHandler? Changed;

    public async Task LoadAsync()
    {
        License = _verifier.Check(await _db.GetSettingAsync(DatabaseService.MultiProductLicenseKey), PaidModules.MultiProduct,
            MachineCode, DateOnly.FromDateTime(DateTime.Today));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ── Activación (pestaña de Configuración) ─────────────────

    [ObservableProperty] private string _activationKey = "";
    [ObservableProperty] private string _activationMessage = "";

    /// <summary>Comprueba y guarda una clave. Devuelve el resultado para mostrarlo.</summary>
    public async Task<LicenseCheck> ActivateAsync(string key)
    {
        var check = _verifier.Check(key, PaidModules.MultiProduct, MachineCode, DateOnly.FromDateTime(DateTime.Today));
        if (check.IsValid)
        {
            await _db.SetSettingAsync(DatabaseService.MultiProductLicenseKey, new string(key.Where(c => !char.IsWhiteSpace(c)).ToArray()));
            License = check;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        return check;
    }

    [RelayCommand]
    private async Task ActivateAsync()
    {
        try
        {
            var check = await ActivateAsync(ActivationKey);
            ActivationMessage = check.Describe();
            if (check.IsValid) ActivationKey = "";
        }
        catch (Exception ex)
        {
            ActivationMessage = $"No se pudo guardar la clave: {ex.Message}";
        }
    }

    [RelayCommand]
    private void CopyMachineCode()
    {
        try
        {
            Clipboard.SetText(MachineCode);
            ActivationMessage = "Código de equipo copiado. Envíelo a su proveedor para recibir la clave.";
        }
        catch (Exception ex)
        {
            ActivationMessage = $"No se pudo copiar: {ex.Message}";
        }
    }
}
