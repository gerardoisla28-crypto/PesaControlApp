using PesaControl.Core.Models;

namespace PesaControl.Core.Services;

/// <summary>
/// Báscula virtual para probar el pesaje por ejes sin báscula: un camión tipo 690 (RS 2RD 3RD) sube un conjunto,
/// se detiene, sube el siguiente y al final se va. Alterna un camión en norma con otro que cumple el total de
/// 45 t pero excede el conjunto doble.
/// </summary>
public class AxleSimulatorProtocol : IWeighingProtocol, IRawTrafficSource, IDisposable
{
    /// <summary>Segundos que el camión se queda detenido con cada conjunto arriba.</summary>
    public const double StopSeconds = 20;
    /// <summary>Segundos detenido con el camión completo, para registrar la pesada.</summary>
    public const double FullStopSeconds = 40;
    private const double EmptySeconds = 5;
    private const double MoveSeconds = 2;

    /// <summary>Kilos de cada conjunto de los dos camiones que se alternan.</summary>
    public static IReadOnlyList<IReadOnlyList<decimal>> Trucks { get; } =
    [
        [6_500m, 16_900m, 20_600m],   // 44.000 kg, en norma
        [6_000m, 20_000m, 18_000m],   // 44.000 kg, el conjunto doble excede 2.000 kg
    ];

    private readonly Random _random = new();
    private CancellationTokenSource? _cts;
    private DateTime _startUtc;
    private decimal _offset;

    public string Name => "Simulador por ejes (demostración)";
    public bool IsConnected { get; private set; }

    public event EventHandler<WeightReading>? WeightChanged;
    public event EventHandler<bool>? ConnectionStatusChanged;
    public event EventHandler<string>? ErrorOccurred;
    public event EventHandler<RawTraffic>? RawTraffic;

    /// <summary>Peso sobre la báscula y si el camión se está moviendo, a los segundos indicados desde que se conectó.</summary>
    public static (decimal Kg, bool Moving) StateAt(double seconds)
    {
        var cycle = CycleSeconds(Trucks[0].Count);
        var truck = Trucks[(int)(seconds / cycle) % Trucks.Count];
        var t = seconds % cycle;

        if (t < EmptySeconds) return (0m, false);
        t -= EmptySeconds;

        var on = 0m;
        for (var i = 0; i < truck.Count; i++)
        {
            if (t < MoveSeconds) return (on + truck[i] * (decimal)(t / MoveSeconds), true);
            t -= MoveSeconds;
            on += truck[i];

            var stop = i == truck.Count - 1 ? FullStopSeconds : StopSeconds;
            if (t < stop) return (on, false);
            t -= stop;
        }
        return (on * (decimal)Math.Max(0, 1 - t / MoveSeconds), true);
    }

    public static double CycleSeconds(int groups)
        => EmptySeconds + groups * MoveSeconds + (groups - 1) * StopSeconds + FullStopSeconds + MoveSeconds;

    public Task ConnectAsync(CommunicationConfig config)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        _startUtc = DateTime.UtcNow;
        IsConnected = true;
        ConnectionStatusChanged?.Invoke(this, true);
        _ = RunAsync(Math.Clamp(config.ReadIntervalMs, 50, 1000), _cts.Token);
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        _cts?.Cancel();
        if (IsConnected)
        {
            IsConnected = false;
            ConnectionStatusChanged?.Invoke(this, false);
        }
        return Task.CompletedTask;
    }

    public Task<WeightReading> ReadWeightAsync() => Task.FromResult(BuildReading());

    public Task<bool> TareAsync()
    {
        _offset = StateAt((DateTime.UtcNow - _startUtc).TotalSeconds).Kg;
        return Task.FromResult(true);
    }

    public Task<bool> ZeroAsync()
    {
        _offset = 0;
        return Task.FromResult(true);
    }

    private async Task RunAsync(int intervalMs, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                WeightChanged?.Invoke(this, BuildReading());
                await Task.Delay(intervalMs, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Error del simulador: {ex.Message}");
        }
    }

    private WeightReading BuildReading()
    {
        var (kg, moving) = StateAt((DateTime.UtcNow - _startUtc).TotalSeconds);
        var noise = kg <= 0 ? 0 : moving ? _random.Next(-15, 16) : _random.Next(-1, 2);
        var value = Math.Round(kg - _offset + noise);
        var frame = $"{(moving ? "US" : "ST")},GS,{value,8:0} kg\r\n";
        RawTraffic?.Invoke(this, new RawTraffic(System.Text.Encoding.ASCII.GetBytes(frame), false, DateTime.Now));
        return new WeightReading { Value = value, IsStable = !moving, Timestamp = DateTime.Now, RawData = frame.TrimEnd() };
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
