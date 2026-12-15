using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Data;
using PesaControl.Data.Repositories;

namespace PesaControl.UI.ViewModels;

public partial class CameraViewModel : ObservableObject
{
    private readonly ICameraService _cameraService;
    private readonly DatabaseService _dbService;
    private readonly IDvrService _dvrService;
    private Timer? _dvrStreamTimer;

    // ── Existing camera mode ──
    [ObservableProperty] private CameraConfig? _selectedCamera;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isPreviewRunning;
    [ObservableProperty] private ImageSource? _currentFrame;
    [ObservableProperty] private string _statusMessage = "Listo";

    [ObservableProperty] private bool _isDvrMode;

    // ── Alta de cámaras USB, IP y RTSP ──
    [ObservableProperty] private bool _isCameraSetupOpen;
    [ObservableProperty] private string _cameraName = "Cámara 1";
    [ObservableProperty] private CameraType _cameraType = CameraType.USB;
    [ObservableProperty] private string _cameraUrl = "0";
    [ObservableProperty] private string _cameraSetupStatus = "";

    public CameraType[] CameraTypes { get; } = Enum.GetValues<CameraType>();

    /// <summary>Ayuda bajo el campo de dirección, según el tipo elegido.</summary>
    public string CameraUrlHint => CameraType switch
    {
        CameraType.USB => "Número de la cámara en este PC: 0 es la primera, 1 la segunda.",
        CameraType.IP => "Dirección del video, por ejemplo http://192.168.1.200/video",
        _ => "Dirección RTSP, por ejemplo rtsp://usuario:clave@192.168.1.200:554/stream1",
    };

    partial void OnCameraTypeChanged(CameraType value) => OnPropertyChanged(nameof(CameraUrlHint));

    partial void OnSelectedCameraChanged(CameraConfig? value)
    {
        if (value is null) return;
        CameraName = value.Name;
        CameraType = value.Type;
        CameraUrl = value.Url;
        CameraSetupStatus = "";
    }

    [RelayCommand]
    private void NewCameraConfig()
    {
        SelectedCamera = null;
        CameraName = $"Cámara {Cameras.Count + 1}";
        CameraType = CameraType.USB;
        CameraUrl = "0";
        CameraSetupStatus = "Complete los datos y pulse Guardar.";
        IsCameraSetupOpen = true;
    }

    [RelayCommand]
    private async Task SaveCameraConfigAsync()
    {
        var name = CameraName.Trim();
        var url = CameraUrl.Trim();
        if (name.Length == 0)
        {
            CameraSetupStatus = "Escriba un nombre para la cámara.";
            return;
        }
        if (CameraType == CameraType.USB ? !int.TryParse(url, out var index) || index < 0 : url.Length == 0)
        {
            CameraSetupStatus = CameraType == CameraType.USB
                ? "Para una cámara USB escriba su número: 0, 1, 2..."
                : "Escriba la dirección de la cámara.";
            return;
        }

        try
        {
            await using var ctx = _dbService.CreateContext();
            var repo = new Repository<CameraConfig>(ctx);
            int id;
            if (SelectedCamera is null)
            {
                var added = await repo.AddAsync(new CameraConfig { Name = name, Type = CameraType, Url = url, IsActive = true });
                id = added.Id;
            }
            else
            {
                var existing = await repo.GetByIdAsync(SelectedCamera.Id);
                if (existing is null)
                {
                    CameraSetupStatus = "La cámara ya no existe. Pulse + Nueva para crearla otra vez.";
                    await LoadCamerasAsync();
                    return;
                }
                existing.Name = name;
                existing.Type = CameraType;
                existing.Url = url;
                await repo.UpdateAsync(existing);
                id = existing.Id;
            }

            await LoadCamerasAsync(id);
            CameraSetupStatus = $"Guardada «{name}». Pulse Conectar para probarla.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Cámaras", $"No se pudo guardar la cámara «{name}»", ex);
            CameraSetupStatus = $"No se pudo guardar: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DeleteCameraConfigAsync()
    {
        if (SelectedCamera is not { } camera)
        {
            CameraSetupStatus = "Elija en la lista la cámara que quiere quitar.";
            return;
        }

        try
        {
            if (IsPreviewRunning) await DisconnectCameraAsync();
            await using var ctx = _dbService.CreateContext();
            var repo = new Repository<CameraConfig>(ctx);
            if (await repo.GetByIdAsync(camera.Id) is { } existing)
                await repo.DeleteAsync(existing);
            SelectedCamera = null;
            await LoadCamerasAsync();
            CameraSetupStatus = $"Se quitó «{camera.Name}».";
        }
        catch (Exception ex)
        {
            AppLog.Error("Cámaras", $"No se pudo quitar la cámara «{camera.Name}»", ex);
            CameraSetupStatus = $"No se pudo quitar: {ex.Message}";
        }
    }

    // ── DVR mode ──
    [ObservableProperty] private DvrConfig? _selectedDvrConfig;
    [ObservableProperty] private bool _isDvrConnected;
    [ObservableProperty] private bool _isDvrSetupOpen;

    // DVR setup fields
    [ObservableProperty] private string _dvrIpAddress = "192.168.1.100";
    [ObservableProperty] private int _dvrHttpPort = 80;
    [ObservableProperty] private int _dvrRtspPort = 554;
    [ObservableProperty] private string _dvrUsername = "admin";
    [ObservableProperty] private string _dvrPassword = "";
    [ObservableProperty] private string _dvrName = "DVR Dahua";
    [ObservableProperty] private string _dvrSetupStatus = "";
    [ObservableProperty] private bool _isDvrTesting;

    // DVR channel frames
    [ObservableProperty] private ImageSource? _dvrFrame1;
    [ObservableProperty] private ImageSource? _dvrFrame2;
    [ObservableProperty] private ImageSource? _dvrFrame3;
    [ObservableProperty] private ImageSource? _dvrFrame4;
    [ObservableProperty] private string _dvrStatus1 = "Inactivo";
    [ObservableProperty] private string _dvrStatus2 = "Inactivo";
    [ObservableProperty] private string _dvrStatus3 = "Inactivo";
    [ObservableProperty] private string _dvrStatus4 = "Inactivo";
    [ObservableProperty] private bool _dvrChannel1Active;
    [ObservableProperty] private bool _dvrChannel2Active;
    [ObservableProperty] private bool _dvrChannel3Active;
    [ObservableProperty] private bool _dvrChannel4Active;
    [ObservableProperty] private bool _dvrChannel1Preview;
    [ObservableProperty] private bool _dvrChannel2Preview;
    [ObservableProperty] private bool _dvrChannel3Preview;
    [ObservableProperty] private bool _dvrChannel4Preview;
    [ObservableProperty] private int _selectedPtzChannel = 1;

    public ObservableCollection<CameraConfig> Cameras { get; } = [];

    /// <summary>True si hay al menos una cámara configurada (se "detecta" cámara).</summary>
    public bool HasCameras => Cameras.Count > 0;

    // Decisión manual del administrador: mostrar o no la cámara en la ventana de Pesaje.
    private const string ShowCameraKey = "weighing_show_camera";
    private bool _loadingDisplayFlag;
    [ObservableProperty] private bool _showCameraInWeighing = true;

    partial void OnShowCameraInWeighingChanged(bool value)
    {
        if (_loadingDisplayFlag) return;
        _ = SaveShowCameraAsync(value);
    }

    private async Task SaveShowCameraAsync(bool value)
    {
        try { await _dbService.SetFlagAsync(ShowCameraKey, value); }
        catch (Exception ex) { App.Current.Dispatcher.Invoke(() => StatusMessage = $"No se pudo guardar la preferencia: {ex.Message}"); }
    }

    private async Task LoadShowCameraAsync()
    {
        try
        {
            var value = await _dbService.GetFlagAsync(ShowCameraKey, true);
            _loadingDisplayFlag = true;
            App.Current.Dispatcher.Invoke(() => ShowCameraInWeighing = value);
        }
        catch { /* si falla, se muestra */ }
        finally { _loadingDisplayFlag = false; }
    }
    public ObservableCollection<DvrConfig> DvrConfigs { get; } = [];
    public int[] ChannelNumbers => [1, 2, 3, 4];

    // ── Fotos de los pesajes ──
    // Carpeta raíz (vacía = carpeta local del equipo) y canales del DVR que se fotografían en entrada y salida.
    [ObservableProperty] private string _photosRoot = "";
    [ObservableProperty] private bool _photoDvrChannel1 = true;
    [ObservableProperty] private bool _photoDvrChannel2 = true;
    [ObservableProperty] private bool _photoDvrChannel3 = true;
    [ObservableProperty] private bool _photoDvrChannel4 = true;
    [ObservableProperty] private string _photoSettingsStatus = "";

    public string DefaultPhotosRoot => DatabaseSettings.DefaultPhotosDirectory;

    private void LoadPhotoSettings()
    {
        PhotosRoot = DatabaseSettings.ConfiguredPhotosDirectory ?? "";
        var channels = PhotoStorage.DvrChannels;
        PhotoDvrChannel1 = channels.Contains(1);
        PhotoDvrChannel2 = channels.Contains(2);
        PhotoDvrChannel3 = channels.Contains(3);
        PhotoDvrChannel4 = channels.Contains(4);
        var env = Environment.GetEnvironmentVariable(DatabaseSettings.PhotosEnvironmentVariable);
        PhotoSettingsStatus = string.IsNullOrWhiteSpace(env)
            ? $"Las fotos se guardan en {PhotoStorage.Root}"
            : $"La variable {DatabaseSettings.PhotosEnvironmentVariable} fija la carpeta en {env}";
    }

    [RelayCommand]
    private void BrowsePhotosRoot()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Carpeta donde se guardan las fotos de los pesajes" };
        if (Directory.Exists(PhotoStorage.Root)) dialog.InitialDirectory = PhotoStorage.Root;
        if (dialog.ShowDialog() == true) PhotosRoot = dialog.FolderName;
    }

    [RelayCommand]
    private async Task SavePhotoSettingsAsync()
    {
        var root = string.IsNullOrWhiteSpace(PhotosRoot) ? null : PhotosRoot.Trim();
        try
        {
            // Se comprueba que se pueda escribir antes de guardar: una carpeta compartida sin permisos
            // dejaría todos los pesajes sin fotos.
            if (root is not null)
            {
                Directory.CreateDirectory(root);
                var probe = Path.Combine(root, $".pesacontrol-prueba-{Guid.NewGuid():N}.tmp");
                await File.WriteAllTextAsync(probe, "ok");
                File.Delete(probe);
            }

            var channels = new[] { PhotoDvrChannel1, PhotoDvrChannel2, PhotoDvrChannel3, PhotoDvrChannel4 }
                .Select((on, i) => (on, channel: i + 1)).Where(c => c.on).Select(c => c.channel);
            await PhotoStorage.SaveSettingsAsync(_dbService, root, channels);
            PhotoSettingsStatus = $"Guardado. Las fotos nuevas se guardan en {PhotoStorage.Root}";
        }
        catch (Exception ex)
        {
            AppLog.Error("Fotos", $"No se pudo guardar la carpeta de fotos «{root}»", ex);
            PhotoSettingsStatus = $"No se guardó: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenErrorLog()
    {
        try
        {
            Directory.CreateDirectory(AppLog.Directory);
            var target = File.Exists(AppLog.CurrentFile) ? AppLog.CurrentFile : AppLog.Directory;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            PhotoSettingsStatus = $"No se pudo abrir el registro ({AppLog.Directory}): {ex.Message}";
        }
    }

    public CameraViewModel(ICameraService cameraService, IDvrService dvrService, DatabaseService dbService)
    {
        _cameraService = cameraService;
        _dvrService = dvrService;
        _dbService = dbService;

        _cameraService.FrameCaptured += OnFrameCaptured;
        _cameraService.ConnectionStatusChanged += OnConnectionStatusChanged;
        _cameraService.ErrorOccurred += (_, err) =>
        {
            AppLog.DeviceError("Cámaras", "Cámara", err);
            App.Current.Dispatcher.Invoke(() => StatusMessage = $"Error: {err}");
        };

        _dvrService.ConnectionStatusChanged += OnDvrConnectionChanged;
        _dvrService.ErrorOccurred += (_, err) =>
        {
            AppLog.DeviceError("DVR", "DVR", err);
            App.Current.Dispatcher.Invoke(() => StatusMessage = $"DVR error: {err}");
        };

        Cameras.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasCameras));

        _ = LoadCamerasAsync();
        _ = LoadDvrConfigsAsync();
        _ = LoadShowCameraAsync();
        LoadPhotoSettings();
    }

    // ── Existing camera commands ──

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (SelectedCamera == null)
        {
            StatusMessage = "Seleccione una cámara";
            return;
        }

        try
        {
            StatusMessage = "Conectando...";
            await _cameraService.ConnectAsync(SelectedCamera);
            await _cameraService.StartPreviewAsync();
            IsPreviewRunning = true;
            StatusMessage = $"Conectado a {SelectedCamera.Name}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DisconnectCameraAsync()
    {
        await _cameraService.DisconnectAsync();
        IsPreviewRunning = false;
        CurrentFrame = null;
        StatusMessage = "Desconectado";
    }

    [RelayCommand]
    private async Task CaptureStillAsync()
    {
        try
        {
            var jpeg = await _cameraService.CaptureStillAsync();
            CurrentFrame = BytesToImageSource(jpeg);
            StatusMessage = "Foto capturada";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error al capturar: {ex.Message}";
        }
    }

    [RelayCommand]
    private void SwitchToDvr()
    {
        IsDvrMode = true;
        StatusMessage = "DVR Multicanal";
    }

    [RelayCommand]
    private void SwitchToCamera()
    {
        IsDvrMode = false;
        StatusMessage = "Cámara individual";
    }

    // ── DVR commands ──

    [RelayCommand]
    private async Task ConnectDvrAsync()
    {
        if (SelectedDvrConfig == null)
        {
            StatusMessage = "Seleccione una configuración DVR";
            return;
        }

        try
        {
            StatusMessage = "Conectando al DVR...";
            await _dvrService.ConnectAsync(SelectedDvrConfig);
            IsDvrConnected = true;
            StatusMessage = $"DVR conectado: {SelectedDvrConfig.Name}";
            StartDvrStream();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error DVR: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DisconnectDvrAsync()
    {
        StopDvrStream();
        await _dvrService.DisconnectAsync();
        IsDvrConnected = false;
        DvrFrame1 = DvrFrame2 = DvrFrame3 = DvrFrame4 = null;
        DvrStatus1 = DvrStatus2 = DvrStatus3 = DvrStatus4 = "Inactivo";
        DvrChannel1Preview = DvrChannel2Preview = DvrChannel3Preview = DvrChannel4Preview = false;
        StatusMessage = "DVR desconectado";
    }

    [RelayCommand]
    private void ToggleDvrSetup()
    {
        IsDvrSetupOpen = !IsDvrSetupOpen;
        if (IsDvrSetupOpen)
            _ = LoadDvrConfigsAsync();
    }

    [RelayCommand]
    private async Task TestDvrConnectionAsync()
    {
        IsDvrTesting = true;
        DvrSetupStatus = "Probando...";
        try
        {
            var testConfig = new DvrConfig
            {
                IpAddress = DvrIpAddress,
                HttpPort = DvrHttpPort,
                Username = DvrUsername,
                Password = DvrPassword
            };
            var ok = await _dvrService.TestConnectionAsync(testConfig);
            DvrSetupStatus = ok ? "Conexión exitosa" : "Error: no hay respuesta";
        }
        catch (Exception ex)
        {
            DvrSetupStatus = $"Error: {ex.Message}";
        }
        finally
        {
            IsDvrTesting = false;
        }
    }

    [RelayCommand]
    private async Task SaveDvrConfigAsync()
    {
        try
        {
            var ctx = _dbService.CreateContext();
            var repo = new Repository<DvrConfig>(ctx);

            if (SelectedDvrConfig == null)
            {
                var config = new DvrConfig
                {
                    Name = DvrName,
                    IpAddress = DvrIpAddress,
                    HttpPort = DvrHttpPort,
                    RtspPort = DvrRtspPort,
                    Username = DvrUsername,
                    Password = DvrPassword,
                    MaxChannels = 4,
                    IsActive = true
                };
                await repo.AddAsync(config);
            }
            else
            {
                SelectedDvrConfig.Name = DvrName;
                SelectedDvrConfig.IpAddress = DvrIpAddress;
                SelectedDvrConfig.HttpPort = DvrHttpPort;
                SelectedDvrConfig.RtspPort = DvrRtspPort;
                SelectedDvrConfig.Username = DvrUsername;
                SelectedDvrConfig.Password = DvrPassword;
                await repo.UpdateAsync(SelectedDvrConfig);
            }

            DvrSetupStatus = "Configuración guardada";
            await LoadDvrConfigsAsync();
        }
        catch (Exception ex)
        {
            DvrSetupStatus = $"Error al guardar: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DeleteDvrConfigAsync()
    {
        if (SelectedDvrConfig == null) return;
        try
        {
            var ctx = _dbService.CreateContext();
            var repo = new Repository<DvrConfig>(ctx);
            await repo.DeleteAsync(SelectedDvrConfig);
            SelectedDvrConfig = null;
            DvrSetupStatus = "Configuración eliminada";
            await LoadDvrConfigsAsync();
        }
        catch (Exception ex)
        {
            DvrSetupStatus = $"Error: {ex.Message}";
        }
    }

    [RelayCommand]
    private void SelectDvrConfig(DvrConfig? config)
    {
        if (config == null) return;
        SelectedDvrConfig = config;
        DvrName = config.Name;
        DvrIpAddress = config.IpAddress;
        DvrHttpPort = config.HttpPort;
        DvrRtspPort = config.RtspPort;
        DvrUsername = config.Username;
        DvrPassword = config.Password;
    }

    [RelayCommand]
    private void NewDvrConfig()
    {
        SelectedDvrConfig = null;
        DvrName = "DVR Dahua";
        DvrIpAddress = "192.168.1.100";
        DvrHttpPort = 80;
        DvrRtspPort = 554;
        DvrUsername = "admin";
        DvrPassword = "";
    }

    // ── DVR Channel controls ──

    [RelayCommand]
    private void ToggleDvrChannel(int channel)
    {
        switch (channel)
        {
            case 1: DvrChannel1Active = !DvrChannel1Active; DvrChannel1Preview = DvrChannel1Active; DvrStatus1 = DvrChannel1Active ? "En vivo" : "Inactivo"; break;
            case 2: DvrChannel2Active = !DvrChannel2Active; DvrChannel2Preview = DvrChannel2Active; DvrStatus2 = DvrChannel2Active ? "En vivo" : "Inactivo"; break;
            case 3: DvrChannel3Active = !DvrChannel3Active; DvrChannel3Preview = DvrChannel3Active; DvrStatus3 = DvrChannel3Active ? "En vivo" : "Inactivo"; break;
            case 4: DvrChannel4Active = !DvrChannel4Active; DvrChannel4Preview = DvrChannel4Active; DvrStatus4 = DvrChannel4Active ? "En vivo" : "Inactivo"; break;
        }
    }

    [RelayCommand]
    private void ActivateAllChannels()
    {
        DvrChannel1Active = DvrChannel2Active = DvrChannel3Active = DvrChannel4Active = true;
        DvrChannel1Preview = DvrChannel2Preview = DvrChannel3Preview = DvrChannel4Preview = true;
        DvrStatus1 = DvrStatus2 = DvrStatus3 = DvrStatus4 = "En vivo";
    }

    [RelayCommand]
    private void StopAllDvrChannels()
    {
        DvrChannel1Active = DvrChannel2Active = DvrChannel3Active = DvrChannel4Active = false;
        DvrChannel1Preview = DvrChannel2Preview = DvrChannel3Preview = DvrChannel4Preview = false;
        DvrFrame1 = DvrFrame2 = DvrFrame3 = DvrFrame4 = null;
        DvrStatus1 = DvrStatus2 = DvrStatus3 = DvrStatus4 = "Detenido";
    }

    [RelayCommand]
    private async Task CaptureDvrSnapshotAsync(int channel)
    {
        if (!IsDvrConnected) return;
        try
        {
            var jpeg = await _dvrService.CaptureSnapshotAsync(channel);
            var img = BytesToImageSource(jpeg);
            switch (channel)
            {
                case 1: DvrFrame1 = img; break;
                case 2: DvrFrame2 = img; break;
                case 3: DvrFrame3 = img; break;
                case 4: DvrFrame4 = img; break;
            }
            StatusMessage = $"Snapshot CH{channel} capturado";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error CH{channel}: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task CaptureAllDvrSnapshotsAsync()
    {
        for (int ch = 1; ch <= 4; ch++)
            await CaptureDvrSnapshotAsync(ch);
    }

    // ── PTZ ──

    [RelayCommand]
    private async Task PtzMoveAsync(string direction)
    {
        if (!IsDvrConnected) return;
        if (!Enum.TryParse<PtzDirection>(direction, out var dir)) return;
        try
        {
            await _dvrService.PtzMoveAsync(SelectedPtzChannel, dir, 32);
            await Task.Delay(250);
            await _dvrService.PtzStopAsync(SelectedPtzChannel);
        }
        catch (Exception ex)
        {
            StatusMessage = $"PTZ error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task PtzGotoPresetAsync(string presetStr)
    {
        if (!IsDvrConnected || !int.TryParse(presetStr, out var preset)) return;
        try
        {
            await _dvrService.PtzGotoPresetAsync(SelectedPtzChannel, preset);
            StatusMessage = $"Preset {preset} - CH{SelectedPtzChannel}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task PtzSetPresetAsync(string presetStr)
    {
        if (!IsDvrConnected || !int.TryParse(presetStr, out var preset)) return;
        try
        {
            await _dvrService.PtzSetPresetAsync(SelectedPtzChannel, preset);
            StatusMessage = $"Preset {preset} guardado";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
    }

    // ── Internal ──

    private void StartDvrStream()
    {
        _dvrStreamTimer = new Timer(async _ =>
        {
            if (!IsDvrConnected) return;

            for (int ch = 1; ch <= 4; ch++)
            {
                bool isPreview = ch switch { 1 => DvrChannel1Preview, 2 => DvrChannel2Preview, 3 => DvrChannel3Preview, 4 => DvrChannel4Preview, _ => false };
                if (!isPreview) continue;

                try
                {
                    var jpeg = await _dvrService.CaptureSnapshotAsync(ch);
                    var img = BytesToImageSource(jpeg);
                    App.Current.Dispatcher.Invoke(() =>
                    {
                        switch (ch)
                        {
                            case 1: DvrFrame1 = img; break;
                            case 2: DvrFrame2 = img; break;
                            case 3: DvrFrame3 = img; break;
                            case 4: DvrFrame4 = img; break;
                        }
                    });
                    await Task.Delay(50);
                }
                catch { }
            }
        }, null, 0, 300);
    }

    private void StopDvrStream()
    {
        _dvrStreamTimer?.Dispose();
        _dvrStreamTimer = null;
    }

    // La captura corre en otro hilo y puede seguir enviando cuadros mientras la app se cierra:
    // sin ventana (App.Current nulo o cerrándose) no hay nada que actualizar.
    private static System.Windows.Threading.Dispatcher? LiveDispatcher()
    {
        var dispatcher = App.Current?.Dispatcher;
        return dispatcher is { HasShutdownStarted: false } ? dispatcher : null;
    }

    private void OnFrameCaptured(object? sender, byte[] jpeg)
    {
        // BeginInvoke: el hilo de la cámara no espera a la interfaz (evita bloqueos al cerrar)
        LiveDispatcher()?.BeginInvoke(() =>
        {
            try { CurrentFrame = BytesToImageSource(jpeg); }
            catch { /* cuadro dañado: se descarta */ }
        });
    }

    private void OnConnectionStatusChanged(object? sender, bool connected)
    {
        LiveDispatcher()?.Invoke(() =>
        {
            IsConnected = connected;
            if (!connected)
            {
                IsPreviewRunning = false;
                CurrentFrame = null;
            }
        });
    }

    private void OnDvrConnectionChanged(object? sender, bool connected)
    {
        App.Current.Dispatcher.Invoke(() =>
        {
            IsDvrConnected = connected;
            if (!connected)
            {
                StopDvrStream();
                DvrFrame1 = DvrFrame2 = DvrFrame3 = DvrFrame4 = null;
            }
        });
    }

    private static ImageSource? BytesToImageSource(byte[] bytes)
    {
        if (bytes.Length == 0) return null;
        using var ms = new MemoryStream(bytes);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    // Contexto nuevo en cada carga: así se ven los cambios hechos desde la sección de alta de cámaras.
    private async Task LoadCamerasAsync(int? selectId = null)
    {
        await using var ctx = _dbService.CreateContext();
        var cameras = await new Repository<CameraConfig>(ctx).FindAsync(c => c.IsActive);
        App.Current.Dispatcher.Invoke(() =>
        {
            Cameras.Clear();
            foreach (var c in cameras.OrderBy(c => c.Name)) Cameras.Add(c);
            if (selectId is int id)
                SelectedCamera = Cameras.FirstOrDefault(c => c.Id == id);
        });
    }

    private async Task LoadDvrConfigsAsync()
    {
        var ctx = _dbService.CreateContext();
        var repo = new Repository<DvrConfig>(ctx);
        var items = await repo.GetAllAsync();
        App.Current.Dispatcher.Invoke(() =>
        {
            DvrConfigs.Clear();
            foreach (var d in items) DvrConfigs.Add(d);
        });
    }
}
