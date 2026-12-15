using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Services;

namespace PesaControl.UI.Services;

/// <summary>Un aviso de la franja superior: qué pasó, cuándo, cuántas veces y qué hacer.</summary>
public partial class AlertItem : ObservableObject
{
    public AlertItem(AppLogEntry entry)
    {
        Level = entry.Level;
        Area = entry.Area;
        Source = entry.Source;
        Message = entry.Message;
        FirstTime = entry.Time;
        _time = entry.Time;
        Steps = TroubleshootingGuide.StepsFor(entry.Area, entry.Message);
    }

    public AppLogLevel Level { get; }
    public bool IsError => Level == AppLogLevel.Error;
    public string Area { get; }
    public string? Source { get; }
    public string Message { get; }
    public DateTime FirstTime { get; }
    public IReadOnlyList<string> Steps { get; }

    /// <summary>"Báscula (Báscula 1)" o solo el área.</summary>
    public string Title => string.IsNullOrEmpty(Source) || Source == Area ? Area : $"{Area} · {Source}";

    /// <summary>Primer paso, para la franja; el resto está en la ventana de detalle.</summary>
    public string FirstStep => Steps.Count > 0 ? Steps[0] : "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CountText))] private DateTime _time;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CountText))] private int _count = 1;
    /// <summary>El equipo volvió a responder: el aviso queda en el historial pero sale de la franja.</summary>
    [ObservableProperty] private bool _isResolved;

    public string CountText => Count > 1 ? $"{Count} veces, última a las {Time:HH:mm:ss}" : "";

    public bool Matches(AppLogEntry e) => e.Level == Level && e.Area == Area && e.Source == Source && e.Message == Message;
}

/// <summary>
/// Reúne los errores de todos los equipos y pantallas (todo lo que pasa por <see cref="AppLog"/>)
/// para mostrarlos en la franja fija de la ventana principal, visible desde cualquier pantalla.
/// </summary>
public partial class AlertCenter : ObservableObject
{
    public const int MaxHistory = 100;

    public static AlertCenter Instance { get; } = new();

    /// <summary>Historial de la sesión, el más reciente primero.</summary>
    public ObservableCollection<AlertItem> History { get; } = [];

    /// <summary>Aviso que muestra la franja; null si no hay nada pendiente.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasCurrent))] private AlertItem? _current;

    public bool HasCurrent => Current is not null;

    /// <summary>Avisos sin resolver además del que se ve en la franja.</summary>
    [ObservableProperty] private int _otherPending;

    private AlertCenter()
    {
        AppLog.Logged += OnLogged;
    }

    private void OnLogged(AppLogEntry entry) => OnUi(() => Add(entry));

    /// <summary>Agrega un aviso (también se puede usar sin pasar por el archivo de registro).</summary>
    public void Add(AppLogEntry entry)
    {
        // El mismo error repetido (un equipo que no responde) se cuenta en vez de duplicarse.
        var existing = History.FirstOrDefault(i => !i.IsResolved && i.Matches(entry));
        if (existing is not null)
        {
            existing.Time = entry.Time;
            existing.Count++;
            History.Move(History.IndexOf(existing), 0);
            Current = existing;
        }
        else
        {
            var item = new AlertItem(entry);
            History.Insert(0, item);
            while (History.Count > MaxHistory) History.RemoveAt(History.Count - 1);
            Current = item;
        }
        UpdatePending();
    }

    /// <summary>
    /// El equipo volvió a funcionar (p. ej. la báscula reconectó): sus avisos salen de la franja.
    /// </summary>
    public void Resolve(string area, string source) => OnUi(() =>
    {
        foreach (var item in History.Where(i => !i.IsResolved && i.Area == area && i.Source == source))
            item.IsResolved = true;
        if (Current is { IsResolved: true })
            Current = History.FirstOrDefault(i => !i.IsResolved);
        UpdatePending();
    });

    /// <summary>El operador ya vio el aviso: se oculta hasta el próximo error (queda en el historial).</summary>
    [RelayCommand]
    private void Dismiss()
    {
        if (Current is not null) Current.IsResolved = true;
        Current = History.FirstOrDefault(i => !i.IsResolved);
        UpdatePending();
    }

    [RelayCommand]
    private void DismissAll()
    {
        foreach (var item in History) item.IsResolved = true;
        Current = null;
        UpdatePending();
    }

    [RelayCommand]
    private void ShowDetails() => AlertsWindow.ShowFor(this, Current);

    [RelayCommand]
    private static void OpenLog()
    {
        try
        {
            Directory.CreateDirectory(AppLog.Directory);
            var target = File.Exists(AppLog.CurrentFile) ? AppLog.CurrentFile : AppLog.Directory;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo abrir el registro ({AppLog.Directory}): {ex.Message}",
                "Registro de errores", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UpdatePending()
        => OtherPending = History.Count(i => !i.IsResolved && !ReferenceEquals(i, Current));

    private static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
