using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PesaControl.Core.Models;
using PesaControl.Core.Services;
using PesaControl.Data.Data;

namespace PesaControl.UI.Views;

/// <summary>Una foto del pesaje con el nombre de la fuente que la tomó.</summary>
public sealed record PhotoItem(string Label, ImageSource Source);

public partial class FotoPopup : Window
{
    public string TicketInfo { get; }
    public IReadOnlyList<PhotoItem> EntryPhotos { get; }
    public IReadOnlyList<PhotoItem> ExitPhotos { get; }
    public bool HasEntryPhoto => EntryPhotos.Count > 0;
    public bool HasExitPhoto => ExitPhotos.Count > 0;
    public bool NoPhotos => !HasEntryPhoto && !HasExitPhoto;

    public FotoPopup(WeighingRecord record)
    {
        TicketInfo = $"Ticket: {record.TicketNumber} — {record.LicensePlate}";
        EntryPhotos = LoadAll(record.PhotoPath);
        ExitPhotos = LoadAll(record.PhotoPathExit);

        InitializeComponent();
        DataContext = this;
    }

    private static List<PhotoItem> LoadAll(string? stored)
    {
        var items = new List<PhotoItem>();
        foreach (var path in PhotoStorage.ExistingFiles(stored))
        {
            try
            {
                items.Add(new PhotoItem(SourceLabel(path), LoadImage(path)));
            }
            catch (Exception ex)
            {
                // Un archivo dañado no impide ver las demás fotos, pero queda registrado.
                AppLog.Error("Fotos", $"No se pudo abrir la foto {path}", ex);
            }
        }
        return items;
    }

    // Los nombres terminan en -cam o -chN (ver PhotoCaptureService); los antiguos no tienen fuente.
    private static string SourceLabel(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var suffix = name[(name.LastIndexOf('-') + 1)..];
        if (suffix == "cam") return "Cámara";
        if (suffix.StartsWith("ch") && int.TryParse(suffix[2..], out var channel)) return $"DVR canal {channel}";
        return "Cámara";
    }

    private static BitmapImage LoadImage(string path)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.UriSource = new Uri(path, UriKind.Absolute);
        img.EndInit();
        img.Freeze();
        return img;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
