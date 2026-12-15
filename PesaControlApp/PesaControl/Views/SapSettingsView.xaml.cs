using System.Windows;
using System.Windows.Controls;
using PesaControl.UI.ViewModels;

namespace PesaControl.UI.Views;

public partial class SapSettingsView : UserControl
{
    private bool _syncing;

    public SapSettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
    }

    // PasswordBox no admite enlace: se copia a mano en ambos sentidos.
    private void Attach()
    {
        if (DataContext is not SapSettingsViewModel vm) return;
        SyncFromViewModel(vm);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SapSettingsViewModel.Password) && SapPassword.Password != vm.Password)
                SyncFromViewModel(vm);
        };
    }

    private void SyncFromViewModel(SapSettingsViewModel vm)
    {
        _syncing = true;
        SapPassword.Password = vm.Password;
        _syncing = false;
    }

    private void SapPassword_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_syncing && DataContext is SapSettingsViewModel vm) vm.Password = SapPassword.Password;
    }
}
