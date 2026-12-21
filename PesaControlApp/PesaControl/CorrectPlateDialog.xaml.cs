using System.Windows;
using System.Windows.Controls;
using PesaControl.Core.Models;
using PesaControl.UI.Behaviors;

namespace PesaControl.UI;

/// <summary>Pide la patente correcta de un camión en planta, con el mismo formato que la pantalla de Pesaje.</summary>
public partial class CorrectPlateDialog : Window
{
    private string? _plate;

    private CorrectPlateDialog(WeighingRecord record)
    {
        InitializeComponent();
        DetailText.Text = $"Ticket {record.TicketNumber}. Patente registrada: {record.LicensePlate}. El cambio queda anotado en el pesaje.";
        PlateBox.Text = record.LicensePlate;
        TextBoxBehaviors.SetPlateCountry(PlateBox, record.PlateCountry);
        Loaded += (_, _) => { PlateBox.Focus(); PlateBox.SelectAll(); };
    }

    /// <summary>Devuelve la patente nueva, o null si el operador vuelve atrás (botón, X o Esc).</summary>
    public static string? Ask(WeighingRecord record)
    {
        var dialog = new CorrectPlateDialog(record)
        {
            Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                    ?? Application.Current.MainWindow
        };
        return dialog.ShowDialog() == true ? dialog._plate : null;
    }

    private void Plate_Changed(object sender, TextChangedEventArgs e) => ErrorText.Visibility = Visibility.Collapsed;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _plate = PlateCorrection.Normalize(PlateBox.Text);
        if (_plate.Length == 0)
        {
            ErrorText.Text = "Escriba la patente.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }
}
