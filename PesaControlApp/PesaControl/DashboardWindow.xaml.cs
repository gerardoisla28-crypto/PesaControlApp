using System.Linq;
using System.Windows;
using Microsoft.EntityFrameworkCore;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Data;
using PesaControl.Data.Repositories;
using PesaControl.Data.Services;
using PesaControl.UI.Services;
using PesaControl.UI.ViewModels;

namespace PesaControl.UI;

public partial class DashboardWindow : Window
{
    private readonly DashboardViewModel _dashboardVm;
    private readonly ScaleManager _scaleManager;
    private readonly AccessAutomationViewModel _accessAutomation;

    // La base de datos es realmente asíncrona (PostgreSQL): esperar sus consultas con .GetResult() en el
    // hilo de la interfaz provoca un bloqueo, así que se cargan aquí antes de crear la ventana.
    public static async Task<DashboardWindow> CreateAsync(User currentUser)
    {
        var dbService = new DatabaseService();

        var scaleManager = new ScaleManager();
        var scaleConfigs = await LoadScaleConfigsAsync(dbService);
        await scaleManager.InitializeAsync(scaleConfigs);

        using var configCtx = dbService.CreateContext();
        var sysConfigs = await new Repository<SystemConfig>(configCtx).GetAllAsync();

        var modules = new ModulesViewModel(dbService);
        await modules.LoadAsync();

        // Módulo SAP (de pago): sin clave válida queda inactivo y no se ve en Pesaje ni en Catálogos.
        var sap = new SapModuleViewModel(dbService);
        try { await sap.LoadAsync(); }
        catch (Exception ex) { AppLog.Error(SapModuleViewModel.AlertArea, "No se pudo leer la configuración de SAP", ex); }

        // Módulo «Varios productos por pesaje»: lo habilita el SuperAdmin; apagado, un producto por pesaje.
        var multiProduct = new MultiProductModuleViewModel(dbService);
        try { await multiProduct.LoadAsync(); }
        catch (Exception ex) { AppLog.Error("Configuración", "No se pudo leer si el módulo de varios productos está habilitado", ex); }

        return new DashboardWindow(currentUser, dbService, scaleManager, sysConfigs, modules, sap, multiProduct);
    }

    private DashboardWindow(User currentUser, DatabaseService dbService, ScaleManager scaleManager, List<SystemConfig> sysConfigs,
        ModulesViewModel modules, SapModuleViewModel sap, MultiProductModuleViewModel multiProduct)
    {
        InitializeComponent();

        _scaleManager = scaleManager;

        // Choose data service (local for now; remote mode will be added later)
        IWeighingDataService dataService = new LocalWeighingDataService(dbService);
        var exportImport = new ExportImportService(dbService);

        var weighingVm = new WeighingViewModel(_scaleManager, dataService, dbService);
        weighingVm.SetCurrentUser(currentUser);
        var barrierVm = new BarrierViewModel(dbService);
        var trafficLightVm = new TrafficLightViewModel(dbService);

        var registrosVm = new RegistrosViewModel(dbService, currentUser.Role);
        var usersVm = new UsersViewModel(dbService, currentUser);
        var controlsVm = new ControlsViewModel(dbService, barrierVm, trafficLightVm);

        // Barrera y semáforo automáticos en el pesaje (se encienden en Configuración › Control)
        _accessAutomation = new AccessAutomationViewModel(dbService, _scaleManager, barrierVm, trafficLightVm, modules)
        {
            DefaultScaleName = () => weighingVm.EntryScaleName
        };
        controlsVm.Automation = _accessAutomation;
        controlsVm.Modules = modules;
        weighingVm.AccessAutomation = _accessAutomation;
        weighingVm.Modules = modules;
        weighingVm.Sap = sap;
        weighingVm.MultiProduct = multiProduct;
        var settingsVm = new SettingsViewModel(dbService, _scaleManager, weighingVm, exportImport, currentUser)
        {
            SapVM = new SapSettingsViewModel(sap),
            MultiProductVM = multiProduct
        };
        var catalogsVm = new CatalogsViewModel(dbService) { Sap = sap };

        var dvrService = new DahuaDvrService();

        _dashboardVm = new DashboardViewModel(currentUser)
        {
            Modules = modules,
            WeighingVM = weighingVm,
            RegistrosVM = registrosVm,
            ControlsVM = controlsVm,
            UsersVM = usersVm,
            SettingsVM = settingsVm,
            CatalogsVM = catalogsVm,
            ReportesVM = new ReportesViewModel(dbService),
            CurrentViewModel = weighingVm
        };

        // Cámaras y Control viven dentro de Configuración (solo el administrador las ve)
        settingsVm.ControlsVM = controlsVm;
        settingsVm.Modules = modules;

        // Al cambiar los módulos instalados: lo apagado se desconecta y la automatización se ajusta
        modules.Changed += async (_, _) =>
        {
            if (!modules.AccessEnabled && barrierVm.IsConnected)
                await controlsVm.DisconnectCommand.ExecuteAsync(null);
            if (!modules.CameraEnabled && _dashboardVm.CameraVM is { } cam && cam.IsPreviewRunning)
                await cam.DisconnectCameraCommand.ExecuteAsync(null);
            await _accessAutomation.ReapplyAsync();
        };

        DataContext = _dashboardVm;
        Closing += OnWindowClosing;

        // Al cerrar se sueltan los puertos y se detienen las lecturas. Se hace en otro hilo para no bloquear la ventana.
        Closed += (_, _) => _ = Task.Run(async () =>
        {
            try { await _scaleManager.DisconnectAllAsync(); } catch { }
            try { await sap.DisposeAsync(); } catch { }
        });
        sap.Start();

        _ = InitializeCameraAsync(dbService, weighingVm, controlsVm, dvrService);
        _ = _accessAutomation.InitializeAsync(controlsVm);
    }

    private bool _closeConfirmed;
    private bool _accessSafe;

    // Al cerrar la ventana con cambios sin guardar se cancela el cierre y se pregunta; si el usuario
    // confirma, se vuelve a cerrar. La pregunta y el segundo Close() van después del evento: WPF no permite
    // llamar a Close() mientras la ventana se está cerrando y la excepción dejaba la app a medio cerrar.
    // Con la automatización de acceso encendida, antes de cerrar se deja el semáforo en rojo (estado seguro).
    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var needsConfirm = !_closeConfirmed && _dashboardVm.HasPendingChanges;
        var needsSafeState = !_accessSafe && _accessAutomation.IsEnabled;
        if (!needsConfirm && !needsSafeState) return;

        e.Cancel = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, async () =>
        {
            try
            {
                if (needsConfirm && !await _dashboardVm.CanLeaveCurrentAsync()) return;
                _closeConfirmed = true;

                if (needsSafeState)
                {
                    try { await _accessAutomation.ShutdownAsync(); } catch { /* el vigilante del equipo actuará solo */ }
                    _accessSafe = true;
                }

                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"No se pudo cerrar la ventana: {ex.Message}", PesaControl.Core.Models.AppBrand.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        });
    }

    private static async Task<List<ScaleConfig>> LoadScaleConfigsAsync(DatabaseService dbService)
    {
        var ctx = dbService.CreateContext();
        var repo = new Repository<ScaleConfig>(ctx);
        var scales = (await repo.GetAllAsync()).Where(c => c.IsActive).OrderBy(c => c.SortOrder).ToList();
        await dbService.LoadScaleOptionsAsync(scales);
        return scales;
    }

    private async Task InitializeCameraAsync(DatabaseService dbService, WeighingViewModel weighingVm, ControlsViewModel controlsVm, IDvrService dvrService)
    {
        try { await PhotoStorage.LoadSettingsAsync(dbService); }
        catch (Exception ex)
        {
            // Sin la configuración se usa la carpeta local: las fotos se siguen guardando, pero se deja constancia.
            AppLog.Error("Fotos", "No se pudo leer la configuración de fotos; se usa la carpeta local", ex);
        }

        var cameraService = new CameraService();
        weighingVm.SetPhotoSources(cameraService, dvrService);

        var cameraVm = new CameraViewModel(cameraService, dvrService, dbService);

        _dashboardVm.CameraVM = cameraVm;
        _dashboardVm.SettingsVM!.CameraVM = cameraVm;
        weighingVm.CameraVM = cameraVm;
        weighingVm.ControlsVM = controlsVm;
    }
}
