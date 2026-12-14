using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO.Ports;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Data;
using PesaControl.Data.Repositories;
using PesaControl.UI.Services;

namespace PesaControl.UI.ViewModels;

/// <summary>Un equipo de control de acceso: su barrera y su semáforo, que se guardan como dos filas con el mismo nombre.</summary>
public class ArduinoDeviceOption
{
    public string Name { get; set; } = "";
    public BarrierConfig BarrierConfig { get; set; } = new();
    public TrafficLightConfig TrafficLightConfig { get; set; } = new();
    public string PortName => BarrierConfig.PortName;

    public string DisplayName => BarrierConfig.ConnectionType switch
    {
        DeviceConnectionType.ModbusRTU => $"{Name} (Modbus RTU, {BarrierConfig.PortName})",
        DeviceConnectionType.ModbusTCP => $"{Name} (Modbus TCP, {BarrierConfig.IpAddress})",
        _ => $"{Name} (Arduino, {BarrierConfig.PortName})"
    };
}

public partial class ControlsViewModel : ObservableObject, IUnsavedChanges
{
    private readonly DatabaseService _dbService;
    private bool _isSyncing;

    public BarrierViewModel BarrierVM { get; }
    public TrafficLightViewModel TrafficLightVM { get; }

    /// <summary>Automatización del pesaje (se asigna al crear el panel).</summary>
    public AccessAutomationViewModel? Automation { get; set; }

    /// <summary>Módulos instalados: la pantalla Control solo muestra la barrera y el semáforo que existen.</summary>
    public ModulesViewModel? Modules { get; set; }

    private readonly Task _devicesLoaded;

    /// <summary>Servicio único de barrera + semáforo del equipo conectado (Arduino o Modbus).</summary>
    private IDisposable? _sharedService;

    [ObservableProperty] private ArduinoDeviceOption? _selectedDevice;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string _statusMessage = "Listo";

    // ── Qué se muestra en la ventana de Pesaje (decisión manual del operador) ──
    // Útil, por ejemplo, si el semáforo está quemado y no se sabría si está en rojo o verde.
    private const string ShowBarrierKey = "weighing_show_barrier";
    private const string ShowTrafficLightKey = "weighing_show_traffic_light";
    private bool _loadingDisplayFlags;

    [ObservableProperty] private bool _showBarrierInWeighing = true;
    [ObservableProperty] private bool _showTrafficLightInWeighing = true;

    partial void OnShowBarrierInWeighingChanged(bool value) => SaveDisplayFlag(ShowBarrierKey, value);
    partial void OnShowTrafficLightInWeighingChanged(bool value) => SaveDisplayFlag(ShowTrafficLightKey, value);

    private async void SaveDisplayFlag(string key, bool value)
    {
        if (_loadingDisplayFlags) return;
        try { await _dbService.SetFlagAsync(key, value); }
        catch (Exception ex) { StatusMessage = $"No se pudo guardar la preferencia: {ex.Message}"; }
    }

    private async Task LoadDisplayFlagsAsync()
    {
        try
        {
            var barrier = await _dbService.GetFlagAsync(ShowBarrierKey, true);
            var light = await _dbService.GetFlagAsync(ShowTrafficLightKey, true);
            _loadingDisplayFlags = true;
            App.Current.Dispatcher.Invoke(() =>
            {
                ShowBarrierInWeighing = barrier;
                ShowTrafficLightInWeighing = light;
            });
        }
        catch { /* si falla, se muestran ambas */ }
        finally { _loadingDisplayFlags = false; }
    }

    public ObservableCollection<ArduinoDeviceOption> Devices { get; } = new();

    // ── Cambios sin guardar ──
    private readonly EditorTracker _deviceEditor;

    partial void OnIsDeviceEditorOpenChanged(bool value)
    {
        if (!value) _deviceEditor.End();
    }

    private bool DeviceDirty => IsDeviceEditorOpen && _deviceEditor.IsDirty;

    private bool AutomationDirty => Automation?.HasUnsavedChanges == true;

    public bool HasUnsavedChanges => DeviceDirty || AutomationDirty || BarrierVM.HasUnsavedChanges || TrafficLightVM.HasUnsavedChanges;

    public string UnsavedChangesDescription => string.Join(", ", new[]
    {
        DeviceDirty ? "Dispositivo" : null,
        AutomationDirty ? Automation!.UnsavedChangesDescription : null,
        BarrierVM.HasUnsavedChanges ? BarrierVM.UnsavedChangesDescription : null,
        TrafficLightVM.HasUnsavedChanges ? TrafficLightVM.UnsavedChangesDescription : null
    }.Where(x => x is not null));

    public async Task<bool> SaveChangesAsync()
    {
        if (DeviceDirty) { await SaveDeviceAsync(); if (IsDeviceEditorOpen) return false; }
        if (AutomationDirty && !await Automation!.SaveChangesAsync()) return false;
        if (BarrierVM.HasUnsavedChanges && !await BarrierVM.SaveChangesAsync()) return false;
        if (TrafficLightVM.HasUnsavedChanges && !await TrafficLightVM.SaveChangesAsync()) return false;
        return true;
    }

    public void DiscardChanges()
    {
        CancelDeviceEditor();
        Automation?.DiscardChanges();
        BarrierVM.DiscardChanges();
        TrafficLightVM.DiscardChanges();
    }

    // ── Editor ──
    [ObservableProperty] private bool _isDeviceEditorOpen;
    [ObservableProperty] private string _editingName = "";
    [ObservableProperty] private string _editingPort = "COM3";
    [ObservableProperty] private int _editingBaudRate = 9600;
    private bool _isEditMode;
    private ArduinoDeviceOption? _editingDevice;

    // Tipo de equipo: 0 = Arduino (serie), 1 = Modbus RTU, 2 = Modbus TCP
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSerialType), nameof(IsTcpType), nameof(IsModbusType), nameof(IsArduinoType))]
    private int _editingTypeIndex;

    [ObservableProperty] private string _editingSlaveIdText = "1";
    [ObservableProperty] private string _editingIp = "192.168.1.200";
    [ObservableProperty] private string _editingTcpPortText = "502";
    [ObservableProperty] private string _editingOpenCoilText = "0";
    [ObservableProperty] private string _editingPulseMsText = "0";
    [ObservableProperty] private string _editingCloseCoilText = "1";

    // Semáforo Modbus: 0 = una bobina por luz, 1 = un registro con un valor por color
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCoilLight), nameof(IsRegisterLight))]
    private int _editingLightModeIndex;

    [ObservableProperty] private string _editingRedCoilText = "2";
    [ObservableProperty] private string _editingGreenCoilText = "3";
    [ObservableProperty] private string _editingRegisterText = "0";
    [ObservableProperty] private string _editingRedValueText = "1";
    [ObservableProperty] private string _editingGreenValueText = "3";
    [ObservableProperty] private string _editingOffValueText = "0";
    [ObservableProperty] private string _editingError = "";

    public string[] DeviceTypeNames => ["Arduino (puerto serie)", "Módulo Modbus RTU (puerto serie)", "Módulo Modbus TCP (red)"];
    public string[] LightModeNames => ["Una bobina (relé) por luz", "Un registro con un valor por color"];

    public bool IsArduinoType => EditingTypeIndex == 0;
    public bool IsSerialType => EditingTypeIndex != 2;
    public bool IsTcpType => EditingTypeIndex == 2;
    public bool IsModbusType => EditingTypeIndex != 0;
    public bool IsCoilLight => EditingLightModeIndex == 0;
    public bool IsRegisterLight => EditingLightModeIndex == 1;

    public int[] BaudRates => [300, 600, 1200, 2400, 4800, 9600, 14400, 19200, 38400, 57600, 115200];
    public string[] AvailablePorts => SerialPort.GetPortNames();

    public ControlsViewModel(DatabaseService dbService, BarrierViewModel barrierVm, TrafficLightViewModel trafficLightVm)
    {
        _dbService = dbService;
        BarrierVM = barrierVm;
        _deviceEditor = new EditorTracker(() => EditorTracker.Snap(EditingName, EditingPort, EditingBaudRate,
            EditingTypeIndex, EditingSlaveIdText, EditingIp, EditingTcpPortText, EditingOpenCoilText, EditingPulseMsText,
            EditingCloseCoilText, EditingLightModeIndex, EditingRedCoilText, EditingGreenCoilText, EditingRegisterText,
            EditingRedValueText, EditingGreenValueText, EditingOffValueText));
        TrafficLightVM = trafficLightVm;

        BarrierVM.PropertyChanged += OnBarrierPropertyChanged;

        _devicesLoaded = LoadDevicesAsync();
        _ = LoadDisplayFlagsAsync();
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (SelectedDevice == null)
        {
            StatusMessage = "Seleccione un dispositivo";
            return;
        }

        await ConnectDeviceAsync(SelectedDevice);
        if (BarrierVM.IsConnected && Automation != null)
            await Automation.RememberDeviceAsync(SelectedDevice.Name);
    }

    /// <summary>Conecta el equipo con ese nombre o, si no existe, el primero de la lista (arranque automático).</summary>
    public async Task ConnectByNameAsync(string name)
    {
        await _devicesLoaded;
        var device = Devices.FirstOrDefault(d => d.Name == name) ?? Devices.FirstOrDefault();
        if (device is null) return;

        SelectedDevice = device;
        await ConnectDeviceAsync(device);
    }

    private async Task ConnectDeviceAsync(ArduinoDeviceOption device)
    {
        try
        {
            StatusMessage = "Conectando...";
            await DisconnectDevicesAsync();

            // Barrera y semáforo del mismo equipo comparten la conexión (un solo puerto o socket)
            if (device.BarrierConfig.ConnectionType == DeviceConnectionType.Serial)
            {
                var arduino = new ArduinoAccessService();
                arduino.SetBarrierConfig(device.BarrierConfig);
                arduino.SetTrafficLightConfig(device.TrafficLightConfig);
                SetSharedService(arduino, arduino, arduino);
            }
            else
            {
                var modbus = new ModbusAccessService();
                modbus.SetBarrierConfig(device.BarrierConfig);
                modbus.SetTrafficLightConfig(device.TrafficLightConfig);
                SetSharedService(modbus, modbus, modbus);
            }

            BarrierVM.SelectedBarrier = device.BarrierConfig;
            TrafficLightVM.SelectedTrafficLight = device.TrafficLightConfig;

            await BarrierVM.ConnectCommand.ExecuteAsync(null);
            if (!BarrierVM.IsConnected)
                StatusMessage = BarrierVM.StatusMessage;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
    }

    private void SetSharedService(IDisposable owner, IBarrierService barrier, ITrafficLightService light)
    {
        _sharedService?.Dispose();
        _sharedService = owner;
        BarrierVM.SetExternalService(barrier);
        TrafficLightVM.SetExternalService(light);
    }

    private async Task DisconnectDevicesAsync()
    {
        await BarrierVM.DisconnectCommand.ExecuteAsync(null);
        await TrafficLightVM.DisconnectCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        try
        {
            // Con la automatización encendida el semáforo queda en rojo (estado seguro), no apagado
            var color = Automation?.IsEnabled == true ? TrafficLightColor.Red : TrafficLightColor.Off;
            await TrafficLightVM.SetColorSafeAsync(color);
            await DisconnectDevicesAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
    }

    // ── CRUD ──

    [RelayCommand]
    private void AddDevice()
    {
        _isEditMode = false;
        _editingDevice = null;
        LoadEditor($"Equipo {Devices.Count + 1}", new BarrierConfig { PortName = "COM3", BaudRate = 9600 }, new TrafficLightConfig());
        _deviceEditor.Begin();
        IsDeviceEditorOpen = true;
    }

    [RelayCommand]
    private void EditDevice()
    {
        if (SelectedDevice == null) return;
        _isEditMode = true;
        _editingDevice = SelectedDevice;
        LoadEditor(SelectedDevice.Name, SelectedDevice.BarrierConfig, SelectedDevice.TrafficLightConfig);
        _deviceEditor.Begin();
        IsDeviceEditorOpen = true;
    }

    private void LoadEditor(string name, BarrierConfig b, TrafficLightConfig t)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        EditingName = name;
        EditingTypeIndex = b.ConnectionType switch
        {
            DeviceConnectionType.ModbusRTU => 1,
            DeviceConnectionType.ModbusTCP => 2,
            _ => 0
        };
        EditingPort = b.PortName;
        EditingBaudRate = b.BaudRate;
        EditingSlaveIdText = b.SlaveId.ToString(inv);
        EditingIp = b.IpAddress;
        EditingTcpPortText = b.TcpPort.ToString(inv);
        EditingOpenCoilText = b.CoilAddress.ToString(inv);
        EditingPulseMsText = b.PulseMs.ToString(inv);
        EditingCloseCoilText = b.CloseCoilAddress.ToString(inv);
        EditingLightModeIndex = t.OutputMode == TrafficLightOutputMode.Register ? 1 : 0;
        EditingRedCoilText = t.RedCoilAddress.ToString(inv);
        EditingGreenCoilText = t.GreenCoilAddress.ToString(inv);
        EditingRegisterText = t.RegisterAddress.ToString(inv);
        EditingRedValueText = t.RedValue.ToString(inv);
        EditingGreenValueText = t.GreenValue.ToString(inv);
        EditingOffValueText = t.OffValue.ToString(inv);
        EditingError = "";
    }

    /// <summary>Copia el editor a las dos configuraciones. Devuelve un mensaje si algún dato no es válido.</summary>
    private string? ApplyEditor(BarrierConfig b, TrafficLightConfig t)
    {
        if (string.IsNullOrWhiteSpace(EditingName)) return "Escriba un nombre para el equipo.";
        var name = EditingName.Trim();
        if (Devices.Any(d => d.Name == name && d != _editingDevice)) return "Ya hay un equipo con ese nombre.";

        var type = EditingTypeIndex switch
        {
            1 => DeviceConnectionType.ModbusRTU,
            2 => DeviceConnectionType.ModbusTCP,
            _ => DeviceConnectionType.Serial
        };

        byte slave = 1;
        int tcpPort = 502, pulse = 0;
        ushort openCoil = 0, closeCoil = 1, redCoil = 2, greenCoil = 3, register = 0, red = 1, green = 3, off = 0;

        if (type != DeviceConnectionType.Serial)
        {
            if (!byte.TryParse(EditingSlaveIdText, out slave) || slave is < 1 or > 247)
                return "La unidad Modbus (esclavo) debe ser de 1 a 247.";
            if (!ushort.TryParse(EditingOpenCoilText, out openCoil)) return "La bobina de abrir no es válida (0 a 65535).";
            if (!int.TryParse(EditingPulseMsText, out pulse) || pulse is < 0 or > 5000)
                return "El pulso debe ser de 0 a 5000 ms (0 = contacto mantenido).";
            if (pulse > 0 && (!ushort.TryParse(EditingCloseCoilText, out closeCoil) || closeCoil == openCoil))
                return "En modo pulso la bobina de cerrar debe ser distinta de la de abrir.";

            if (EditingLightModeIndex == 0)
            {
                if (!ushort.TryParse(EditingRedCoilText, out redCoil) || !ushort.TryParse(EditingGreenCoilText, out greenCoil))
                    return "Las bobinas del semáforo no son válidas (0 a 65535).";
                if (redCoil == greenCoil) return "La luz roja y la verde deben usar bobinas distintas.";
                if (redCoil == openCoil || greenCoil == openCoil || (pulse > 0 && (redCoil == closeCoil || greenCoil == closeCoil)))
                    return "El semáforo no puede usar las mismas bobinas que la barrera.";
            }
            else if (!ushort.TryParse(EditingRegisterText, out register) || !ushort.TryParse(EditingRedValueText, out red)
                     || !ushort.TryParse(EditingGreenValueText, out green) || !ushort.TryParse(EditingOffValueText, out off))
            {
                return "El registro y los valores del semáforo deben ser números de 0 a 65535.";
            }

            if (type == DeviceConnectionType.ModbusTCP)
            {
                if (string.IsNullOrWhiteSpace(EditingIp)) return "Escriba la dirección IP del módulo.";
                if (!int.TryParse(EditingTcpPortText, out tcpPort) || tcpPort is < 1 or > 65535)
                    return "El puerto TCP debe ser de 1 a 65535.";
            }
        }

        if (type != DeviceConnectionType.ModbusTCP && string.IsNullOrWhiteSpace(EditingPort))
            return "Elija el puerto COM.";

        b.Name = $"{name} (Barrera)";
        b.ConnectionType = type;
        b.PortName = EditingPort;
        b.BaudRate = EditingBaudRate;
        b.SlaveId = slave;
        b.IpAddress = EditingIp.Trim();
        b.TcpPort = tcpPort;
        b.CoilAddress = openCoil;
        b.PulseMs = pulse;
        b.CloseCoilAddress = closeCoil;
        b.IsActive = true;

        t.Name = $"{name} (Semáforo)";
        t.ConnectionType = type;
        t.PortName = EditingPort;
        t.BaudRate = EditingBaudRate;
        t.SlaveId = slave;
        t.IpAddress = EditingIp.Trim();
        t.TcpPort = tcpPort;
        t.OutputMode = EditingLightModeIndex == 1 ? TrafficLightOutputMode.Register : TrafficLightOutputMode.Coils;
        t.RedCoilAddress = redCoil;
        t.GreenCoilAddress = greenCoil;
        t.RegisterAddress = register;
        t.RedValue = red;
        t.GreenValue = green;
        t.OffValue = off;
        t.IsActive = true;
        return null;
    }

    [RelayCommand]
    private async Task SaveDeviceAsync()
    {
        var ctx = _dbService.CreateContext();
        var barrierRepo = new Repository<BarrierConfig>(ctx);
        var tlRepo = new Repository<TrafficLightConfig>(ctx);

        if (_isEditMode && _editingDevice != null)
        {
            var error = ApplyEditor(_editingDevice.BarrierConfig, _editingDevice.TrafficLightConfig);
            if (error != null) { EditingError = error; return; }
            _editingDevice.Name = EditingName.Trim();

            await barrierRepo.UpdateAsync(_editingDevice.BarrierConfig);
            await tlRepo.UpdateAsync(_editingDevice.TrafficLightConfig);
        }
        else
        {
            var barrier = new BarrierConfig();
            var tl = new TrafficLightConfig();
            var error = ApplyEditor(barrier, tl);
            if (error != null) { EditingError = error; return; }

            await barrierRepo.AddAsync(barrier);
            await tlRepo.AddAsync(tl);
        }

        IsDeviceEditorOpen = false;
        await LoadDevicesAsync();
        StatusMessage = "Dispositivo guardado";
    }

    [RelayCommand]
    private void CancelDeviceEditor()
    {
        IsDeviceEditorOpen = false;
    }

    [RelayCommand]
    private async Task DeleteDeviceAsync()
    {
        if (SelectedDevice == null) return;
        var ctx = _dbService.CreateContext();
        var barrierRepo = new Repository<BarrierConfig>(ctx);
        var tlRepo = new Repository<TrafficLightConfig>(ctx);

        await barrierRepo.DeleteAsync(SelectedDevice.BarrierConfig);
        await tlRepo.DeleteAsync(SelectedDevice.TrafficLightConfig);

        await LoadDevicesAsync();
        StatusMessage = "Dispositivo eliminado";
    }

    // ── Internal ──

    private async Task LoadDevicesAsync()
    {
        var ctx = _dbService.CreateContext();
        var barrierRepo = new Repository<BarrierConfig>(ctx);
        var tlRepo = new Repository<TrafficLightConfig>(ctx);

        // Clean up orphaned records from old separate configs
        var oldBarriers = (await barrierRepo.FindAsync(b => b.IsActive))
            .Where(b => !b.Name.Contains(" (Barrera)")).ToList();
        var oldTls = (await tlRepo.FindAsync(t => t.IsActive))
            .Where(t => !t.Name.Contains(" (Semáforo)")).ToList();

        foreach (var o in oldBarriers) await barrierRepo.DeleteAsync(o);
        foreach (var o in oldTls) await tlRepo.DeleteAsync(o);

        var barriers = (await barrierRepo.GetAllAsync()).Where(b => b.IsActive).ToList();
        var tls = (await tlRepo.GetAllAsync()).Where(t => t.IsActive).ToList();

        var pairs = from b in barriers
                    join t in tls
                    on b.Name.Replace(" (Barrera)", "").Trim()
                    equals t.Name.Replace(" (Semáforo)", "").Trim()
                    select new ArduinoDeviceOption
                    {
                        Name = b.Name.Replace(" (Barrera)", "").Replace(" (Semáforo)", "").Trim(),
                        BarrierConfig = b,
                        TrafficLightConfig = t
                    };

        App.Current.Dispatcher.Invoke(() =>
        {
            Devices.Clear();
            foreach (var p in pairs)
                Devices.Add(p);
        });
    }

    // async void por ser un manejador de eventos: cualquier excepción que escape cerraría la aplicación,
    // así que todo va dentro de try/catch y, si algo falla, el semáforo queda en rojo (estado seguro).
    private async void OnBarrierPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        try
        {
            await HandleBarrierPropertyChangedAsync(e.PropertyName);
        }
        catch (Exception ex)
        {
            AppLog.Error("Barrera y semáforo", $"Fallo al reaccionar al cambio de {e.PropertyName}", ex);
            StatusMessage = $"Error con la barrera o el semáforo: {ex.Message}";
            try
            {
                await TrafficLightVM.SetColorSafeAsync(TrafficLightColor.Red);
            }
            catch (Exception redError)
            {
                AppLog.Error("Barrera y semáforo", "No se pudo poner el semáforo en rojo", redError);
            }
        }
    }

    private async Task HandleBarrierPropertyChangedAsync(string? propertyName)
    {
        switch (propertyName)
        {
            case nameof(BarrierViewModel.IsConnected):
                IsConnected = BarrierVM.IsConnected;
                if (BarrierVM.IsConnected)
                {
                    if (!TrafficLightVM.IsConnected)
                        await TrafficLightVM.ConnectFirstOrDefaultAsync();
                    await SyncTrafficLightAsync();
                    StatusMessage = "Conectado";
                }
                else
                {
                    if (Automation?.IsEnabled != true)
                        await TrafficLightVM.SetColorSafeAsync(TrafficLightColor.Off);
                    if (TrafficLightVM.IsConnected)
                        await TrafficLightVM.DisconnectCommand.ExecuteAsync(null);
                    StatusMessage = "Desconectado";
                }
                break;

            case nameof(BarrierViewModel.IsOpen):
                await SyncTrafficLightAsync();
                break;
        }
    }

    private async Task SyncTrafficLightAsync()
    {
        if (_isSyncing) return;
        _isSyncing = true;

        try
        {
            // Con la automatización encendida el color lo decide el flujo del pesaje, no la posición de la barrera
            if (BarrierVM.IsConnected && Automation?.IsEnabled != true)
            {
                var color = BarrierVM.IsOpen
                    ? TrafficLightColor.Green
                    : TrafficLightColor.Red;
                await TrafficLightVM.SetColorSafeAsync(color);
            }
        }
        finally
        {
            _isSyncing = false;
        }
    }
}
