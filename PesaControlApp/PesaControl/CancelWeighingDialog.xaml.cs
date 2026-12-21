using System.Windows;
using System.Windows.Controls;
using PesaControl.Core.Models;

namespace PesaControl.UI;

/// <summary>Pide el motivo para anular un pesaje abierto.</summary>
public partial class CancelWeighingDialog : Window
{
    private string? _reason;

    private CancelWeighingDialog(WeighingRecord record)
    {
        InitializeComponent();
        TitleText.Text = $"¿Anular el pesaje {record.TicketNumber} de {record.LicensePlate}?";
        ReasonBox.ItemsSource = CancelReasons.All;
    }

    /// <summary>Devuelve el motivo, o null si el operador vuelve atrás (botón, X o Esc).</summary>
    public static string? Ask(WeighingRecord record)
    {
        var dialog = new CancelWeighingDialog(record)
        {
            Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                    ?? Application.Current.MainWindow
        };
        return dialog.ShowDialog() == true ? dialog._reason : null;
    }

    private void Reason_Changed(object sender, SelectionChangedEventArgs e)
    {
        var isOther = ReasonBox.SelectedItem as string == CancelReasons.Other;
        DetailLabel.Text = isOther ? "Explique el motivo *" : "Detalle (opcional)";
        ErrorText.Visibility = Visibility.Collapsed;
        if (isOther) DetailBox.Focus();
    }

    private void Detail_Changed(object sender, TextChangedEventArgs e) => ErrorText.Visibility = Visibility.Collapsed;

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        _reason = CancelReasons.Compose(ReasonBox.SelectedItem as string, DetailBox.Text);
        if (_reason is null)
        {
            ErrorText.Text = ReasonBox.SelectedItem is null ? "Elija un motivo." : "Explique el motivo.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }
}
