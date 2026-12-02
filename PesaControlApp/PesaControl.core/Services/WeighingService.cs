using PesaControl.Core.Models;

namespace PesaControl.Core.Services;

public class WeighingService
{
    private IWeighingProtocol _protocol;
    private CommunicationConfig _config;
    private readonly List<decimal> _readingsWindow = new();
    private EventHandler<bool>? _connectionHandler;
    private EventHandler<string>? _errorHandler;

    public IWeighingProtocol Protocol => _protocol;
    public bool IsConnected => _protocol.IsConnected;
    public decimal CurrentWeight { get; private set; }
    // Decimales detectados en las lecturas de texto (ASCII/serial/red); en Modbus no se pueden detectar.
    public int DetectedDecimals { get; private set; }
    public bool IsStable { get; private set; }
    public WeightReading? LastReading { get; private set; }
    // Momento (UTC) de la última lectura válida: sirve para no dar por estable un peso que dejó de llegar.
    public DateTime LastUpdateUtc { get; private set; }
    public int StableWindowSize { get; set; } = 5;
    public decimal ToleranceKg { get; set; } = 2m;

    public event EventHandler<decimal>? WeightUpdated;
    public event EventHandler<bool>? StabilityChanged;
    public event EventHandler<string>? ErrorOccurred;
    public event EventHandler<bool>? ConnectionChanged;

    public WeighingService(IWeighingProtocol protocol, CommunicationConfig config)
    {
        _protocol = protocol;
        _config = config;
        WireEvents();
    }

    public async Task SetProtocol(IWeighingProtocol protocol, CommunicationConfig config)
    {
        var oldProtocol = _protocol;
        var wasConnected = oldProtocol.IsConnected;

        UnwireEvents();

        if (wasConnected)
            await oldProtocol.DisconnectAsync();

        (oldProtocol as IDisposable)?.Dispose();

        _protocol = protocol;
        DetectedDecimals = 0;
        _config = config;
        WireEvents();

        // Si estaba conectada, reconectar con la nueva configuración para no quedar en 0 hasta pulsar Conectar.
        if (wasConnected)
            await ConnectAsync();
    }

    public async Task ConnectAsync() => await _protocol.ConnectAsync(_config);
    public Task DisconnectAsync() => _protocol.DisconnectAsync();
    public Task<bool> TareAsync() => _protocol.TareAsync();
    public Task<bool> ZeroAsync() => _protocol.ZeroAsync();
    public async Task RequestWeightAsync()
    {
        var reading = await _protocol.ReadWeightAsync();
        if (reading.Value != 0 || !string.IsNullOrEmpty(reading.RawData))
            OnWeightChanged(this, reading);
    }

    private void WireEvents()
    {
        _protocol.WeightChanged += OnWeightChanged;
        _connectionHandler = (s, c) => ConnectionChanged?.Invoke(this, c);
        _errorHandler = (s, e) => ErrorOccurred?.Invoke(this, e);
        _protocol.ConnectionStatusChanged += _connectionHandler;
        _protocol.ErrorOccurred += _errorHandler;
    }

    private void UnwireEvents()
    {
        _protocol.WeightChanged -= OnWeightChanged;
        if (_connectionHandler != null)
        {
            _protocol.ConnectionStatusChanged -= _connectionHandler;
            _connectionHandler = null;
        }
        if (_errorHandler != null)
        {
            _protocol.ErrorOccurred -= _errorHandler;
            _errorHandler = null;
        }
    }

    private void OnWeightChanged(object? sender, WeightReading reading)
    {
        var isValid = reading.Value != 0 || !string.IsNullOrEmpty(reading.RawData);
        LastReading = isValid ? reading : LastReading;
        if (!isValid) return;

        if (_config.Type is not (ProtocolType.ModbusRtu or ProtocolType.ModbusTcp))
            DetectedDecimals = Math.Max(DetectedDecimals, Math.Clamp((decimal.GetBits(reading.Value)[3] >> 16) & 0xFF, 0, WeightFormat.MaxDecimals));

        CurrentWeight = reading.Value;
        LastUpdateUtc = DateTime.UtcNow;
        WeightUpdated?.Invoke(this, CurrentWeight);

        _readingsWindow.Add(CurrentWeight);
        if (_readingsWindow.Count > StableWindowSize)
            _readingsWindow.RemoveAt(0);

        if (_readingsWindow.Count < 2) return;

        var avg = _readingsWindow.Average();
        var maxDev = _readingsWindow.Max() - _readingsWindow.Min();
        var stable = maxDev <= ToleranceKg && reading.IsStable;

        if (stable != IsStable)
        {
            IsStable = stable;
            StabilityChanged?.Invoke(this, IsStable);
        }
    }
}
