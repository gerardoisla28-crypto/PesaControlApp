using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using PesaControl.Core.Models;
using PesaControl.Data.Data;
using PesaControl.Data.Repositories;
using PesaControl.UI.Services;
using PesaControl.UI.Views;

namespace PesaControl.UI.ViewModels;

public partial class RegistrosViewModel : ObservableObject
{
    private readonly DatabaseService _dbService;
    private readonly IWeighingRepository _weighingRepo;

    [ObservableProperty] private string _searchPlate = "";
    [ObservableProperty] private string _searchTicket = "";
    [ObservableProperty] private DateTime? _filterFrom;
    [ObservableProperty] private DateTime? _filterTo;
    [ObservableProperty] private WeighingStatus? _filterStatus;
    [ObservableProperty] private Product? _filterProduct;
    [ObservableProperty] private Company? _filterCompany;
    [ObservableProperty] private WeighingRecord? _selectedRecord;
    [ObservableProperty] private string _statusMessage = "Listo";

    [ObservableProperty] private int _currentPage = 1;
    [ObservableProperty] private int _totalPages = 1;
    [ObservableProperty] private int _pageSize = 20;
    [ObservableProperty] private int _totalRecords;
    [ObservableProperty] private bool _hasPreviousPage;
    [ObservableProperty] private bool _hasNextPage;
    [ObservableProperty] private string _pageInfo = "";

    public ObservableCollection<WeighingRecord> Records { get; } = new();
    public ObservableCollection<PageItem> PageNumbers { get; } = new();
    public int[] PageSizeOptions { get; } = [10, 20, 50, 100];
    public ObservableCollection<WeighingStatus> Statuses { get; } = new(Enum.GetValues<WeighingStatus>());
    public ObservableCollection<Product> Products { get; } = new();
    public ObservableCollection<Company> Companies { get; } = new();

    public RegistrosViewModel(DatabaseService dbService, string role = UserRoles.Operator)
    {
        _dbService = dbService;
        var ctx = dbService.CreateContext();
        _weighingRepo = new WeighingRepository(ctx);
        InitializeExchange(dbService, role);

        _ = LoadInitialAsync();

        WeakReferenceMessenger.Default.Register<WeighingDataChangedMessage>(this, (r, m) =>
        {
            _ = SearchAsync();
        });
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        try
        {
            StatusMessage = "Buscando...";
            CurrentPage = 1;
            await FetchPageAsync();
            await RefreshFilterIdsAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task GoToPageAsync(object? pageObj)
    {
        int page = pageObj switch
        {
            int i => i,
            string s when int.TryParse(s, out var p) => p,
            _ => 1
        };
        if (page < 1 || page > TotalPages) return;
        CurrentPage = page;
        await FetchPageAsync();
    }

    [RelayCommand]
    private async Task NextPageAsync()
    {
        if (!HasNextPage) return;
        CurrentPage++;
        await FetchPageAsync();
    }

    [RelayCommand]
    private async Task PreviousPageAsync()
    {
        if (!HasPreviousPage) return;
        CurrentPage--;
        await FetchPageAsync();
    }

    // Cambiar cuántos registros se muestran vuelve a la primera página.
    partial void OnPageSizeChanged(int value) => _ = ChangePageSizeAsync();

    private async Task ChangePageSizeAsync()
    {
        try
        {
            CurrentPage = 1;
            await FetchPageAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
    }

    // Números de página: la primera, la última y las vecinas de la actual; los saltos largos se muestran con "…".
    private void BuildPageNumbers()
    {
        PageNumbers.Clear();
        var total = Math.Max(TotalPages, 1);
        var pages = new SortedSet<int> { 1, total };
        for (var p = CurrentPage - 2; p <= CurrentPage + 2; p++)
            if (p >= 1 && p <= total) pages.Add(p);

        var last = 0;
        foreach (var page in pages)
        {
            if (last != 0 && page - last == 2) PageNumbers.Add(new PageItem(last + 1, CurrentPage));
            else if (last != 0 && page - last > 2) PageNumbers.Add(PageItem.Ellipsis);
            PageNumbers.Add(new PageItem(page, CurrentPage));
            last = page;
        }
    }

    private async Task FetchPageAsync()
    {
        var result = await _weighingRepo.GetPagedAsync(
            CurrentPage, PageSize,
            string.IsNullOrWhiteSpace(SearchPlate) ? null : SearchPlate,
            string.IsNullOrWhiteSpace(SearchTicket) ? null : SearchTicket,
            FilterFrom, FilterTo, FilterStatus,
            FilterProduct?.Id, FilterCompany?.Id);

        App.Current.Dispatcher.Invoke(() =>
        {
            DetachSelection();
            Records.Clear();
            foreach (var r in result.Items) Records.Add(r);
            AttachSelection(result.Items);

            TotalRecords = result.TotalCount;
            TotalPages = result.TotalPages;
            HasPreviousPage = CurrentPage > 1;
            HasNextPage = CurrentPage < TotalPages;
            PageInfo = $"Pág {CurrentPage} de {Math.Max(TotalPages, 1)} ({TotalRecords} registros)";
            BuildPageNumbers();
            StatusMessage = $"{TotalRecords} registro(s) encontrado(s)";
        });
    }

    [RelayCommand]
    private async Task ClearFiltersAsync()
    {
        SearchPlate = "";
        SearchTicket = "";
        FilterFrom = null;
        FilterTo = null;
        FilterStatus = null;
        FilterProduct = null;
        FilterCompany = null;
        await SearchAsync();
    }

    [RelayCommand]
    private async Task PrintTicketAsync()
    {
        if (SelectedRecord == null)
        {
            StatusMessage = "Seleccione un registro para imprimir";
            return;
        }

        try
        {
            StatusMessage = "Preparando impresión...";

            var ctx = _dbService.CreateContext();
            var fullRecord = await new WeighingRepository(ctx).GetByIdAsync(SelectedRecord.Id);
            if (fullRecord == null) return;

            var configs = await new Repository<SystemConfig>(ctx).GetAllAsync();
            var header = configs.FirstOrDefault(c => c.Key == "receiving_company")?.Value ?? "PESACONTROL PRO";
            var template = new TicketTemplate { Header = header };

            var dlg = new PrintDialog();
            if (dlg.ShowDialog() != true) return;

            var printer = new WindowsPrinter(dlg.PrintQueue.Name);
            var success = await printer.PrintAsync(fullRecord, template);
            StatusMessage = success ? "Ticket impreso" : "Error al imprimir";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error al imprimir: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ShowPhotos(WeighingRecord? record)
    {
        if (record == null) return;

        if (!PhotoStorage.HasAny(record.PhotoPath) && !PhotoStorage.HasAny(record.PhotoPathExit))
        {
            // Si el pesaje tiene fotos registradas pero no están en la carpeta, se dice dónde se buscaron.
            StatusMessage = string.IsNullOrEmpty(record.PhotoPath) && string.IsNullOrEmpty(record.PhotoPathExit)
                ? "No hay fotos para este registro"
                : $"Las fotos de este registro no se encuentran en {PhotoStorage.Root}";
            return;
        }

        var dialog = new FotoPopup(record);
        dialog.Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        dialog.ShowDialog();
    }

    [RelayCommand]
    private async Task ShowDetailAsync(WeighingRecord? record)
    {
        if (record == null) return;

        using var ctx = _dbService.CreateContext();
        var fullRecord = await new WeighingRepository(ctx).GetByIdAsync(record.Id);
        if (fullRecord == null) return;

        var dialog = new RegistroDetailPopup(fullRecord);
        dialog.Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        dialog.ShowDialog();
    }

    private async Task LoadInitialAsync()
    {
        await SearchAsync();

        using var ctx = _dbService.CreateContext();
        var products = await new Repository<Product>(ctx).GetAllAsync();
        var companies = await new Repository<Company>(ctx).GetAllAsync();

        App.Current.Dispatcher.Invoke(() =>
        {
            Products.Clear();
            foreach (var p in products.OrderBy(x => x.Name)) Products.Add(p);

            Companies.Clear();
            foreach (var c in companies.OrderBy(x => x.Name)) Companies.Add(c);
        });
    }
}

// Un botón de la barra de páginas: un número o los puntos suspensivos de un salto.
public class PageItem
{
    public static PageItem Ellipsis => new(0, 0);

    public PageItem(int number, int currentPage)
    {
        Number = number;
        IsCurrent = number != 0 && number == currentPage;
    }

    public int Number { get; }
    public bool IsCurrent { get; }
    public bool IsEllipsis => Number == 0;
    public string Text => IsEllipsis ? "…" : Number.ToString();
}
