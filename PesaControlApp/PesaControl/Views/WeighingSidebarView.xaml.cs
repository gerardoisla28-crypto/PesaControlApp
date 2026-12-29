using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PesaControl.UI.ViewModels;

namespace PesaControl.UI.Views;

public partial class WeighingSidebarView : UserControl
{
    public WeighingSidebarView()
    {
        InitializeComponent();

        // La columna derecha completa desaparece cuando no hay ninguna tarjeta que mostrar
        // (sin cámara, barrera ni semáforo instalados), para que Pesaje use todo el ancho.
        var visibility = DependencyPropertyDescriptor.FromProperty(VisibilityProperty, typeof(UIElement));
        foreach (var card in Cards)
            visibility.AddValueChanged(card, (_, _) => UpdateOwnVisibility());
        Loaded += (_, _) => UpdateOwnVisibility();
    }

    private UIElement[] Cards => [CameraCard, BarrierCard, TrafficLightCard, AutomationCard];

    private void UpdateOwnVisibility()
    {
        // Barrera y semáforo comparten tarjeta: se oculta solo si no está ninguno de los dos.
        AccessCard.Visibility = AnyVisible(BarrierCard, TrafficLightCard);
        Visibility = AnyVisible(Cards);
    }

    private static Visibility AnyVisible(params UIElement[] cards) =>
        cards.Any(c => c.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;

    private void CameraPreview_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not WeighingViewModel vm || vm.CameraVM?.CurrentFrame == null)
            return;

        var popup = new CameraPreviewPopup(vm.CameraVM.CurrentFrame, vm.CameraVM.SelectedCamera?.Name ?? "Cámara");
        popup.Owner = Window.GetWindow(this);
        popup.ShowDialog();
    }
}
