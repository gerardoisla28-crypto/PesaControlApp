using System.Windows;
using PesaControl.Core.Models;
using PesaControl.Data.Data;

namespace PesaControl.UI;

/// <summary>Primer arranque: qué módulos adicionales tiene este puesto.</summary>
public partial class ModulesWindow : Window
{
    private readonly DatabaseService _database;

    public ModulesWindow(DatabaseService database)
    {
        InitializeComponent();
        _database = database;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _database.SaveInstalledModulesAsync(new InstalledModules(
                CameraBox.IsChecked == true,
                BarrierBox.IsChecked == true,
                TrafficLightBox.IsChecked == true));
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"No se pudo guardar: {ex.Message}";
        }
    }
}
