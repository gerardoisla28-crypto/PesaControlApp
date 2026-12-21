using System.Windows.Controls;
using System.Windows.Threading;
using PesaControl.UI.ViewModels;

namespace PesaControl.UI.Views;

public partial class WeighingView : UserControl
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };

    public WeighingView()
    {
        InitializeComponent();

        // El tiempo en planta avanza solo mientras la pantalla está a la vista.
        _clock.Tick += (_, _) => (DataContext as WeighingViewModel)?.UpdateInPlantTimes();
        Loaded += async (_, _) =>
        {
            _clock.Start();
            if (DataContext is WeighingViewModel vm) await vm.RefreshInPlantAsync();
        };
        Unloaded += (_, _) => _clock.Stop();
    }

    public WeighingView(object viewModel) : this()
    {
        DataContext = viewModel;
    }
}
