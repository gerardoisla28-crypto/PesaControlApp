using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PesaControl.Core.Models;

namespace PesaControl.UI.ViewModels;

/// <summary>Una fila de la carga mixta en Pesaje: producto y kilos (la última fila se lleva el resto del neto).</summary>
public partial class ProductLineEntry : ObservableObject
{
    [ObservableProperty] private Product? _product;
    [ObservableProperty] private string _kgText = "";
    /// <summary>Última fila: sus kilos no se escriben, se calculan con el neto.</summary>
    [ObservableProperty] private bool _isRemainder;
    [ObservableProperty] private string _remainderText = "Resto del neto";
    [ObservableProperty] private int _number;
}

/// <summary>
/// Módulo «Varios productos por pesaje» en Pesaje (lo habilita el SuperAdmin). Con el módulo activo, la casilla «Carga mixta»
/// cambia el producto único por una lista de productos: el operador escribe los kilos de cada uno salvo el
/// último, que se lleva el resto del neto medido. Sin módulo, el pesaje sigue con un solo producto.
/// </summary>
public partial class WeighingViewModel
{
    private MultiProductModuleViewModel? _multiProduct;

    /// <summary>Módulo de varios productos (lo asigna DashboardWindow). Null o apagado: un producto por pesaje.</summary>
    public MultiProductModuleViewModel? MultiProduct
    {
        get => _multiProduct;
        set
        {
            if (_multiProduct is not null) _multiProduct.Changed -= OnMultiProductChanged;
            _multiProduct = value;
            if (_multiProduct is not null) _multiProduct.Changed += OnMultiProductChanged;
            OnMultiProductChanged(this, EventArgs.Empty);
        }
    }

    private void OnMultiProductChanged(object? sender, EventArgs e) => RunOnUi(() =>
    {
        OnPropertyChanged(nameof(IsMultiProductAvailable));
        OnPropertyChanged(nameof(IsMixedLoadActive));
        OnPropertyChanged(nameof(ShowSingleProduct));
    });

    /// <summary>Módulo habilitado por el SuperAdmin: se ofrece la casilla «Carga mixta».</summary>
    public bool IsMultiProductAvailable => MultiProduct?.IsActive == true;

    /// <summary>Casilla «Carga mixta (varios productos)».</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMixedLoadActive), nameof(ShowSingleProduct))]
    private bool _isMixedLoad;

    /// <summary>Se usa la lista de productos (módulo activo y casilla marcada).</summary>
    public bool IsMixedLoadActive => IsMultiProductAvailable && IsMixedLoad;

    public bool ShowSingleProduct => !IsMixedLoadActive;

    public ObservableCollection<ProductLineEntry> ProductLineEntries { get; } = [];

    [ObservableProperty] private string _productLinesHint = "";

    partial void OnIsMixedLoadChanged(bool value)
    {
        if (!value || ProductLineEntries.Count > 0) { UpdateProductLinesPreview(); return; }
        // Al marcar la casilla se parte del producto ya elegido y una fila más.
        AddLine(SelectedProduct, "");
        AddLine(null, "");
    }

    [RelayCommand]
    private void AddProductLine()
    {
        if (ProductLineEntries.Count >= ProductLines.MaxLines)
        {
            ShowWarning($"Una carga mixta admite hasta {ProductLines.MaxLines} productos.");
            return;
        }
        AddLine(null, "");
    }

    [RelayCommand]
    private void RemoveProductLine(ProductLineEntry? entry)
    {
        if (entry is null) return;
        entry.PropertyChanged -= OnLineChanged;
        ProductLineEntries.Remove(entry);
        RenumberLines();
    }

    private void AddLine(Product? product, string kgText)
    {
        var entry = new ProductLineEntry { Product = product, KgText = kgText };
        entry.PropertyChanged += OnLineChanged;
        ProductLineEntries.Add(entry);
        RenumberLines();
    }

    private void OnLineChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProductLineEntry.KgText) or nameof(ProductLineEntry.Product))
            UpdateProductLinesPreview();
    }

    private void RenumberLines()
    {
        for (var i = 0; i < ProductLineEntries.Count; i++)
        {
            ProductLineEntries[i].Number = i + 1;
            ProductLineEntries[i].IsRemainder = i == ProductLineEntries.Count - 1;
        }
        UpdateProductLinesPreview();
    }

    private void ClearProductLines()
    {
        foreach (var entry in ProductLineEntries) entry.PropertyChanged -= OnLineChanged;
        ProductLineEntries.Clear();
        IsMixedLoad = false;
        ProductLinesHint = "";
    }

    /// <summary>Carga en el formulario las líneas de un pesaje abierto (2ª pesada).</summary>
    private void LoadProductLines(WeighingRecord record)
    {
        foreach (var entry in ProductLineEntries) entry.PropertyChanged -= OnLineChanged;
        ProductLineEntries.Clear();
        var lines = record.ProductLineItems;
        if (lines.Count == 0)
        {
            IsMixedLoad = false;
            ProductLinesHint = "";
            return;
        }
        for (var i = 0; i < lines.Count; i++)
        {
            var product = Products.FirstOrDefault(p => p.Id == lines[i].ProductId)
                          ?? new Product { Id = lines[i].ProductId ?? 0, Name = lines[i].ProductName };
            var isLast = i == lines.Count - 1;
            AddLine(product, isLast ? "" : lines[i].Kg.ToString("0.###", CultureInfo.CurrentCulture));
        }
        IsMixedLoad = true;
    }

    /// <summary>Kilos escritos por el operador: acepta "10000", "10.000" o "10.000,5" (cultura del equipo).</summary>
    private static decimal? ParseKg(string text)
    {
        var clean = text.Replace("kg", "", StringComparison.OrdinalIgnoreCase).Trim();
        if (clean.Length == 0) return null;
        return decimal.TryParse(clean, NumberStyles.Number, CultureInfo.CurrentCulture, out var kg) ? kg : null;
    }

    /// <summary>Las filas del formulario como líneas (la última con 0 kg: se calcula al tener el neto).</summary>
    private List<WeighingProductLine> ReadProductLines(out string? error)
    {
        error = null;
        var lines = new List<WeighingProductLine>();
        for (var i = 0; i < ProductLineEntries.Count; i++)
        {
            var e = ProductLineEntries[i];
            decimal kg = 0;
            if (!e.IsRemainder && !string.IsNullOrWhiteSpace(e.KgText))
            {
                if (ParseKg(e.KgText) is not { } parsed)
                {
                    error = $"Los kilos de la línea {i + 1} («{e.KgText}») no son un número.";
                    return [];
                }
                kg = parsed;
            }
            lines.Add(new WeighingProductLine { ProductId = e.Product?.Id is > 0 ? e.Product.Id : null, ProductName = e.Product?.Name ?? "", Kg = kg });
        }
        error ??= ProductLines.Validate(lines);
        return lines;
    }

    /// <summary>
    /// Aplica la carga mixta al pesaje. Con neto (pesaje cerrado) reparte el resto; sin neto (1ª pesada) solo
    /// valida y guarda lo escrito. Devuelve false y avisa si hay que corregir algo: entonces no se guarda nada.
    /// </summary>
    private bool ApplyProductLines(WeighingRecord record, decimal? netKg)
    {
        if (!IsMixedLoadActive)
        {
            // Con el módulo activo y la casilla desmarcada en la 2ª pesada, el pesaje vuelve a un solo producto.
            if (record.HasProductLines && IsMultiProductAvailable)
            {
                record.ProductLinesJson = null;
                record.ProductId = SelectedProduct?.Id;
            }
            // Con el módulo apagado entre la 1ª y la 2ª pesada se respetan las líneas con que se abrió.
            else if (record.HasProductLines && netKg is { } kept)
            {
                var split = ProductLines.Distribute(record.ProductLineItems, kept, record.WeightDecimals);
                if (!split.IsValid) { ShowWarning("No se registró la pesada: " + split.Error); return false; }
                record.ProductLinesJson = ProductLines.Serialize(split.Lines);
            }
            return true;
        }

        var lines = ReadProductLines(out var error);
        if (error is not null)
        {
            ShowWarning("No se registró la pesada: " + error);
            return false;
        }

        if (netKg is { } net)
        {
            var split = ProductLines.Distribute(lines, net, record.WeightDecimals);
            if (!split.IsValid)
            {
                ShowWarning("No se registró la pesada: " + split.Error);
                return false;
            }
            lines = split.Lines.ToList();
        }

        record.ProductLinesJson = ProductLines.Serialize(lines);
        record.ProductId = lines[0].ProductId;
        return true;
    }

    /// <summary>Revisión rápida antes de esperar el peso estable, para no hacer esperar al camión por un dato mal escrito.</summary>
    private bool CheckProductLinesBeforeWeighing()
    {
        if (!IsMixedLoadActive) return true;
        ReadProductLines(out var error);
        if (error is null) return true;
        ShowWarning("No se registró la pesada: " + error);
        return false;
    }

    /// <summary>Muestra en la última fila cuánto le quedaría con el peso actual de la báscula.</summary>
    private void UpdateProductLinesPreview()
    {
        if (ProductLineEntries.Count == 0) return;
        var last = ProductLineEntries[^1];
        var declared = ProductLineEntries.Take(ProductLineEntries.Count - 1).Sum(e => ParseKg(e.KgText) ?? 0m);
        ProductLinesHint = $"Escriba los kilos de cada producto; el último se lleva el resto del neto. Escrito: {WeightFormat.FormatKg(declared, 0)}.";

        decimal? estimatedNet = null;
        if (IsWeighingIn && _currentRecord is not null && _scaleManager.GetByName(ExitScaleName) is { IsConnected: true } scale)
            estimatedNet = Math.Abs(_currentRecord.GrossWeight - scale.CurrentWeight);

        last.RemainderText = estimatedNet is { } net
            ? $"Resto ≈ {WeightFormat.FormatKg(net - declared, 0)} (con el peso actual)"
            : "Resto del neto (se calcula al pesar)";
    }
}
