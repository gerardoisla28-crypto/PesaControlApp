using System.Globalization;
using System.Windows;
using System.Windows.Data;
using PesaControl.UI.Services;

namespace PesaControl.UI;

/// <summary>Historial de avisos de la sesión con los pasos a seguir de cada uno.</summary>
public partial class AlertsWindow : Window
{
    private static AlertsWindow? _open;

    private AlertsWindow(AlertCenter center)
    {
        Resources["StepNumber"] = new StepNumberConverter();
        InitializeComponent();
        DataContext = center;
        UpdateEmpty(center);
        center.History.CollectionChanged += (_, _) => UpdateEmpty(center);
    }

    private void UpdateEmpty(AlertCenter center)
        => EmptyText.Visibility = center.History.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Abre (o trae al frente) la ventana con el aviso indicado elegido.</summary>
    public static void ShowFor(AlertCenter center, AlertItem? selected)
    {
        if (_open is null)
        {
            _open = new AlertsWindow(center)
            {
                Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                        ?? Application.Current.MainWindow
            };
            _open.Closed += (_, _) => _open = null;
            _open.Show();
        }
        else
        {
            _open.Activate();
        }
        _open.HistoryList.SelectedItem = selected ?? center.History.FirstOrDefault();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private sealed class StepNumberConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is int i ? (i + 1).ToString(culture) : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
