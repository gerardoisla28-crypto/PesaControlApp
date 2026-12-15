using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Licensing;
using PesaControl.Core.Models;
using PesaControl.Data.Services.Erp;

namespace PesaControl.UI.ViewModels;

/// <summary>
/// Pestaña Configuración › SAP: activación con clave (módulo de pago), conexión, opciones de envío y cola.
/// </summary>
public partial class SapSettingsViewModel : ObservableObject
{
    public SapModuleViewModel Module { get; }

    public SapSettingsViewModel(SapModuleViewModel module)
    {
        Module = module;
        Module.Changed += (_, _) => OnUi(() =>
        {
            OnPropertyChanged(nameof(LicenseText));
            OnPropertyChanged(nameof(IsLicensed));
        });
    }

    public string[] EditionNames { get; } = ["SAP Business One (Service Layer)", "SAP S/4HANA (API OData)"];
    public string[] UnitNames { get; } = ["Kilogramos", "Toneladas"];

    public bool IsLicensed => Module.IsLicensed;
    public string LicenseText => Module.License.Describe();

    // ── Activación ───────────────────────────────────────────

    [ObservableProperty] private string _activationKey = "";
    [ObservableProperty] private string _activationMessage = "";

    [RelayCommand]
    private async Task ActivateAsync()
    {
        var check = await Module.ActivateAsync(ActivationKey);
        ActivationMessage = check.Describe();
        if (check.IsValid) ActivationKey = "";
    }

    [RelayCommand]
    private void CopyMachineCode()
    {
        try
        {
            Clipboard.SetText(Module.MachineCode);
            ActivationMessage = "Código de equipo copiado. Envíelo a su proveedor para recibir la clave.";
        }
        catch (Exception ex)
        {
            ActivationMessage = $"No se pudo copiar: {ex.Message}";
        }
    }

    // ── Conexión y opciones (lo que se edita) ────────────────

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsBusinessOne), nameof(IsS4))] private int _editionIndex;
    [ObservableProperty] private string _serviceUrl = "";
    [ObservableProperty] private string _companyDb = "";
    [ObservableProperty] private string _client = "";
    [ObservableProperty] private string _userName = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private string _warehouseCode = "";
    [ObservableProperty] private string _plant = "";
    [ObservableProperty] private string _storageLocation = "";
    [ObservableProperty] private int _unitIndex;
    [ObservableProperty] private string _certificateThumbprint = "";
    [ObservableProperty] private bool _sendReceipts = true;
    [ObservableProperty] private bool _sendDispatches = true;

    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _isTesting;

    public bool IsBusinessOne => EditionIndex == 0;
    public bool IsS4 => EditionIndex == 1;

    private SapSettings _saved = new();

    public async Task LoadAsync()
    {
        await Module.LoadAsync();
        Apply(Module.Settings);
        await Module.RefreshQueueAsync();
        OnPropertyChanged(nameof(LicenseText));
        OnPropertyChanged(nameof(IsLicensed));
    }

    private void Apply(SapSettings s)
    {
        _saved = s;
        Enabled = s.Enabled;
        EditionIndex = (int)s.Edition;
        ServiceUrl = s.ServiceUrl;
        CompanyDb = s.CompanyDb;
        Client = s.Client;
        UserName = s.UserName;
        Password = s.Password;
        WarehouseCode = s.WarehouseCode;
        Plant = s.Plant;
        StorageLocation = s.StorageLocation;
        UnitIndex = (int)s.Unit;
        CertificateThumbprint = s.CertificateThumbprint;
        SendReceipts = s.SendReceipts;
        SendDispatches = s.SendDispatches;
        Message = "";
    }

    private SapSettings Edited() => new()
    {
        Enabled = Enabled,
        Edition = (SapEdition)EditionIndex,
        ServiceUrl = ServiceUrl.Trim(),
        CompanyDb = CompanyDb.Trim(),
        Client = Client.Trim(),
        UserName = UserName.Trim(),
        Password = Password,
        WarehouseCode = WarehouseCode.Trim(),
        Plant = Plant.Trim(),
        StorageLocation = StorageLocation.Trim(),
        Unit = (SapQuantityUnit)UnitIndex,
        CertificateThumbprint = ErpHttp.NormalizeThumbprint(CertificateThumbprint),
        SendReceipts = SendReceipts,
        SendDispatches = SendDispatches
    };

    public bool HasChanges
    {
        get
        {
            var e = Edited();
            var s = _saved;
            return e.Enabled != s.Enabled || e.Edition != s.Edition || e.ServiceUrl != s.ServiceUrl.Trim()
                || e.CompanyDb != s.CompanyDb.Trim() || e.Client != s.Client.Trim() || e.UserName != s.UserName.Trim()
                || e.Password != s.Password || e.WarehouseCode != s.WarehouseCode.Trim() || e.Plant != s.Plant.Trim()
                || e.StorageLocation != s.StorageLocation.Trim() || e.Unit != s.Unit
                || e.CertificateThumbprint != ErpHttp.NormalizeThumbprint(s.CertificateThumbprint)
                || e.SendReceipts != s.SendReceipts || e.SendDispatches != s.SendDispatches;
        }
    }

    private string? Validate(SapSettings s)
    {
        if (!s.Enabled) return null;
        if (!IsLicensed) return "Active el módulo con su clave antes de encender el envío.";
        if (string.IsNullOrWhiteSpace(s.ServiceUrl)) return "Falta la dirección del servidor SAP.";
        if (!Uri.TryCreate(s.ServiceUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return "La dirección debe empezar con https:// (SAP no debe recibir la contraseña sin cifrar).";
        if (string.IsNullOrWhiteSpace(s.UserName)) return "Falta el usuario de SAP.";
        if (s.Edition == SapEdition.BusinessOne && string.IsNullOrWhiteSpace(s.CompanyDb))
            return "Falta la base de datos de la empresa (CompanyDB).";
        if (s.Edition == SapEdition.S4Hana && (string.IsNullOrWhiteSpace(s.Plant) || string.IsNullOrWhiteSpace(s.StorageLocation)))
            return "Faltan el centro y el almacén de S/4HANA.";
        if (s.CertificateThumbprint.Length is > 0 and not 64)
            return "La huella del certificado debe ser SHA-256 (64 caracteres hexadecimales).";
        if (!s.SendReceipts && !s.SendDispatches) return "Elija al menos recepciones o despachos.";
        return null;
    }

    [RelayCommand]
    private async Task SaveAsync() => await TrySaveAsync();

    public async Task<bool> TrySaveAsync()
    {
        var edited = Edited();
        if (Validate(edited) is { } error)
        {
            Message = error;
            return false;
        }
        try
        {
            await Module.SaveSettingsAsync(edited);
            Apply(Module.Settings);
            Message = edited.Enabled ? "Guardado. Los pesajes completados se enviarán a SAP." : "Guardado. El envío a SAP está apagado.";
            return true;
        }
        catch (Exception ex)
        {
            Message = $"No se pudo guardar: {ex.Message}";
            return false;
        }
    }

    public void Discard() => Apply(_saved);

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (!IsLicensed)
        {
            Message = "Active el módulo con su clave para probar la conexión.";
            return;
        }
        var edited = Edited();
        edited.Enabled = true;
        if (Validate(edited) is { } error)
        {
            Message = error;
            return;
        }

        IsTesting = true;
        Message = "Probando conexión…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Message = await Module.TestConnectionAsync(edited, cts.Token);
        }
        catch (ErpException ex)
        {
            Message = ex.Message;
        }
        catch (HttpRequestException ex)
        {
            Message = $"No se pudo conectar: {ex.Message}. Revise la dirección, la red y, si el servidor usa un certificado propio, su huella.";
        }
        catch (TaskCanceledException)
        {
            Message = "El servidor SAP no respondió en 30 segundos.";
        }
        finally
        {
            IsTesting = false;
        }
    }

    private static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
