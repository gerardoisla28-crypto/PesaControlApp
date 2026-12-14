using PesaControl.Core.Models;

namespace PesaControl.Core.Services;

public class WeighingService
{
    private IWeighingProtocol _protocol;
    private CommunicationConfig _config;
    // Lecturas desde que el peso entró en la banda de tolerancia actual (para la estabilidad calculada por la app).
    private readonly List<decimal> _band = new();
    private DateTime _bandStartUtc;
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
    /// <summary>Variación máxima (kg) para considerar el peso quieto. Se toma de la configuración de la báscula.</summary>
    public decimal ToleranceKg => _config.StabilityToleranceKg;
    /// <summary>Tiempo (s) que el peso debe quedarse dentro de la tolerancia.</summary>
    public decimal StableSeconds => _config.StabilitySeconds;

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
        _band.Clear();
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

        // Se evalúa siempre (aunque el visor diga inestable) para que la banda siga al peso real.
        var steady = IsSteady(CurrentWeight, LastUpdateUtc);
        var stable = reading.IsStable && steady;

        if (stable != IsStable)
        {
            IsStable = stable;
            StabilityChanged?.Invoke(this, IsStable);
        }
    }

    /// <summary>
    /// El peso está quieto si desde hace <see cref="StableSeconds"/> no se sale de una banda de
    /// <see cref="ToleranceKg"/> kg. Con 0 segundos solo cuenta lo que informa el visor.
    /// </summary>
    private bool IsSteady(decimal weight, DateTime nowUtc)
    {
        if (StableSeconds <= 0) return true;

        _band.Add(weight);
        if (_band.Count == 1) _bandStartUtc = nowUtc;

        if (_band.Max() - _band.Min() > ToleranceKg)
        {
            // Se movió: empieza una banda nueva con esta lectura.
            _band.Clear();
            _band.Add(weight);
            _bandStartUtc = nowUtc;
        }
        else if (_band.Count > 200)
        {
            // Visores que transmiten muy rápido: basta conservar el mínimo y el máximo de la banda.
            var (min, max) = (_band.Min(), _band.Max());
            _band.Clear();
            _band.Add(min);
            _band.Add(max);
        }

        return _band.Count >= 2 && (nowUtc - _bandStartUtc).TotalSeconds >= (double)StableSeconds;
    }
}
