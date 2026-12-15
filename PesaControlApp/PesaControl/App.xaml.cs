using System.Windows;
using PesaControl.Data.Data;
using PesaControl.UI;

namespace PesaControl
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Todo error registrado (AppLog) aparece en la franja de avisos de la ventana principal.
            _ = PesaControl.UI.Services.AlertCenter.Instance;
            DispatcherUnhandledException += (_, args) =>
            {
                // Un fallo inesperado en pantalla no debe cerrar el programa en medio de un pesaje: se registra y se avisa.
                PesaControl.Core.Services.AppLog.Error("Programa", "Error inesperado", args.Exception);
                args.Handled = true;
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                PesaControl.Core.Services.AppLog.Error("Programa", "Error inesperado en segundo plano", args.Exception.GetBaseException());
                args.SetObserved();
            };

            // Números con punto de miles y coma decimal (36.000), también en los bindings XAML.
            var culture = new System.Globalization.CultureInfo("es-CL");
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = culture;
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
            System.Globalization.CultureInfo.CurrentCulture = culture;
            FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
                new FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.GetLanguage(culture.IetfLanguageTag)));

            // Sin ventanas abiertas durante la configuración inicial, la app no debe cerrarse sola.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                var database = new DatabaseService();
                await database.InitializeAsync();

                // Modo demostración: solo con una base aparte (PESACONTROL_DB_PATH); crea usuarios y datos ficticios.
                if (DemoDataSeeder.IsRequested())
                    await DemoDataSeeder.SeedAsync(database);

                // Primer arranque: se crea el SuperAdmin, y desde él el Admin y los demás usuarios.
                // Una base anterior que tiene usuarios pero ningún SuperAdmin lo pide una sola vez.
                string? createdAdmin = null;
                if (!await database.HasSuperAdminAsync())
                {
                    var setup = new InitialAdminWindow(database, await database.HasAnyUserAsync());
                    if (setup.ShowDialog() != true || !setup.Completed)
                    {
                        Shutdown();
                        return;
                    }
                    createdAdmin = setup.CreatedUsername;
                }

                // Sin código de puesto no se puede numerar tickets; también cubre bases creadas antes de este paso.
                if (await database.GetStationCodeAsync() is null)
                {
                    var stationSetup = new StationCodeWindow(database);
                    if (stationSetup.ShowDialog() != true || !stationSetup.Completed)
                    {
                        Shutdown();
                        return;
                    }
                }

                // Módulos adicionales (cámara, barrera, semáforo): se eligen una vez al instalar el puesto.
                // Si se cierra sin guardar se asume todo instalado, como antes, y se volverá a preguntar.
                if (!await database.HasModuleSelectionAsync())
                    new ModulesWindow(database).ShowDialog();

                var login = new UI.MainWindow(database, createdAdmin);
                MainWindow = login;
                ShutdownMode = ShutdownMode.OnLastWindowClose;
                login.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"No se pudo inicializar la base de datos: {ex.Message}", PesaControl.Core.Models.AppBrand.Name, MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
            }
        }
    }

}
