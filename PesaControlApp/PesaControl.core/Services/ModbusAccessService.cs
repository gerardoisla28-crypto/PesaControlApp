using PesaControl.Core.Models;

namespace PesaControl.Core.Services;

/// <summary>
/// Barrera y semáforo en un módulo Modbus (RTU por puerto serie o TCP), sobre una sola conexión compartida.
/// La barrera usa bobinas (contacto mantenido o pulso) y el semáforo bobinas (una por luz) o un registro con un valor por color.
/// Cada orden espera la respuesta del módulo: si no llega, la orden falla y el equipo queda como "no responde".
/// </summary>
public sealed class ModbusAccessService : IBarrierService, ITrafficLightService, IAccessDeviceInfo, IAccessDeviceHealth, IDisposable
{
    private const int HeartbeatIntervalMs = 3000;
    private const int FailuresBeforeUnhealthy = 2;

    private readonly SemaphoreSlim _lock = new(1, 1);
    private ByteChannel? _channel;
    private ModbusClient? _client;
    private BarrierConfig _barrier = new();
    private TrafficLightConfig _light = new();
    private int _connectCount;
    private bool _barrierOpen;
    private TrafficLightColor _color = TrafficLightColor.Off;
    private Timer? _heartbeat;
    private bool _heartbeatEnabled; // lo enciende la automatización del pesaje
    private int _failures;
    private bool _healthy;
    private bool _disposed;

    public string Name => _barrier.Name.Length > 0 ? _barrier.Name : _light.Name;
    public bool IsConnected => _channel?.IsOpen == true;
    public bool HasBarrier => true;
    public bool HasTrafficLight => true;
    public bool IsHealthy => IsConnected && _healthy;

    public event EventHandler<bool>? ConnectionStatusChanged;
    public event EventHandler<string>? ErrorOccurred;
    public event EventHandler<bool>? HealthChanged;
#pragma warning disable CS0067 // Los módulos Modbus no avisan cambios propios de sus salidas
    public event EventHandler? OutputsReset;
#pragma warning restore CS0067

    public void SetBarrierConfig(BarrierConfig config) => _barrier = config;
    public void SetTrafficLightConfig(TrafficLightConfig config) => _light = config;

    // ── Conexión (compartida: barrera y semáforo llaman cada uno a Connect/Disconnect) ──

    Task IBarrierService.ConnectAsync(BarrierConfig config)
    {
        _barrier = config;
        return ConnectInternalAsync(config.ConnectionType, config.PortName, config.BaudRate, config.IpAddress, config.TcpPort);
    }

    Task ITrafficLightService.ConnectAsync(TrafficLightConfig config)
    {
        _light = config;
        return ConnectInternalAsync(config.ConnectionType, config.PortName, config.BaudRate, config.IpAddress, config.TcpPort);
    }

    private async Task ConnectInternalAsync(DeviceConnectionType type, string port, int baud, string ip, int tcpPort)
    {
        await _lock.WaitAsync();
        try
        {
            if (_connectCount == 0)
            {
                ByteChannel channel = type == DeviceConnectionType.ModbusTCP
                    ? new TcpChannel(ip, tcpPort)
                    : new SerialChannel(new CommunicationConfig { PortName = port, BaudRate = baud }, dtrRts: false);

                try
                {
                    await channel.OpenAsync(CancellationToken.None);
                    var client = new ModbusClient(channel, type == DeviceConnectionType.ModbusTCP
                        ? ModbusTransport.Tcp
                        : ModbusTransport.Rtu);

                    if (!await ProbeAsync(client))
                        throw new InvalidOperationException(type == DeviceConnectionType.ModbusTCP
                            ? $"El módulo Modbus en {ip}:{tcpPort} no responde (unidad {_barrier.SlaveId})"
                            : $"El módulo Modbus en {port} no responde (unidad {_barrier.SlaveId})");

                    _channel = channel;
                    _client = client;
                }
                catch
                {
                    channel.Dispose();
                    throw;
                }

                _failures = 0;
                SetHealthy(true);
                ConnectionStatusChanged?.Invoke(this, true);
                StartHeartbeat();
            }
            _connectCount++;
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Error al conectar el módulo Modbus: {ex.Message}");
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Hay un equipo si contesta a la lectura de la bobina de la barrera, aunque sea con una excepción Modbus.</summary>
    private async Task<bool> ProbeAsync(ModbusClient client)
    {
        var coils = await client.ReadCoilsAsync(_barrier.SlaveId, _barrier.CoilAddress, 1, CancellationToken.None);
        if (coils != null)
        {
            _barrierOpen = _barrier.PulseMs <= 0 && coils[0];
            return true;
        }
        return client.LastException != 0;
    }

    public async Task DisconnectAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (_connectCount > 0) _connectCount--;
            if (_connectCount == 0 && _channel != null)
            {
                StopHeartbeat();
                _channel.Dispose();
                _channel = null;
                _client = null;
                SetHealthy(false);
                ConnectionStatusChanged?.Invoke(this, false);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    // ── Barrera ──────────────────────────────────────────

    public Task OpenAsync() => MoveBarrierAsync(true);
    public Task CloseAsync() => MoveBarrierAsync(false);

    private async Task MoveBarrierAsync(bool open)
    {
        await RunAsync(open ? "abrir la barrera" : "cerrar la barrera", async client =>
        {
            var unit = _barrier.SlaveId;
            if (_barrier.PulseMs > 0)
            {
                var coil = open ? _barrier.CoilAddress : _barrier.CloseCoilAddress;
                var other = open ? _barrier.CloseCoilAddress : _barrier.CoilAddress;
                // Nunca las dos bobinas activas a la vez
                if (!await client.WriteSingleCoilAsync(unit, other, false, CancellationToken.None)) return false;
                if (!await client.WriteSingleCoilAsync(unit, coil, true, CancellationToken.None)) return false;
                await Task.Delay(Math.Clamp(_barrier.PulseMs, 50, 5000));
                if (!await client.WriteSingleCoilAsync(unit, coil, false, CancellationToken.None)) return false;
            }
            else if (!await client.WriteSingleCoilAsync(unit, _barrier.CoilAddress, open, CancellationToken.None))
            {
                return false;
            }

            _barrierOpen = open;
            return true;
        });
    }

    public async Task<bool> GetStatusAsync()
    {
        // En modo pulso la bobina vuelve a cero: el estado es la última orden enviada
        if (_barrier.PulseMs > 0) return _barrierOpen;

        var state = false;
        await RunAsync("leer la barrera", async client =>
        {
            var coils = await client.ReadCoilsAsync(_barrier.SlaveId, _barrier.CoilAddress, 1, CancellationToken.None);
            if (coils is null) return false;
            state = coils[0];
            _barrierOpen = state;
            return true;
        });
        return state;
    }

    // ── Semáforo ─────────────────────────────────────────

    public async Task SetColorAsync(TrafficLightColor color)
    {
        await RunAsync("cambiar el semáforo", async client =>
        {
            var unit = _light.SlaveId;
            if (_light.OutputMode == TrafficLightOutputMode.Register)
            {
                var value = color switch
                {
                    TrafficLightColor.Red => _light.RedValue,
                    TrafficLightColor.Yellow => _light.YellowValue,
                    TrafficLightColor.Green => _light.GreenValue,
                    _ => _light.OffValue
                };
                if (!await client.WriteSingleRegisterAsync(unit, _light.RegisterAddress, value, CancellationToken.None))
                    return false;
            }
            else
            {
                // Primero se apaga la luz que sobra, para no dejar nunca rojo y verde encendidos juntos
                var red = color == TrafficLightColor.Red;
                var green = color == TrafficLightColor.Green;
                if (red)
                {
                    if (!await client.WriteSingleCoilAsync(unit, _light.GreenCoilAddress, false, CancellationToken.None)) return false;
                    if (!await client.WriteSingleCoilAsync(unit, _light.RedCoilAddress, true, CancellationToken.None)) return false;
                }
                else
                {
                    if (!await client.WriteSingleCoilAsync(unit, _light.RedCoilAddress, false, CancellationToken.None)) return false;
                    if (!await client.WriteSingleCoilAsync(unit, _light.GreenCoilAddress, green, CancellationToken.None)) return false;
                }
            }

            _color = color;
            return true;
        });
    }

    public Task<TrafficLightColor> GetColorAsync() => Task.FromResult(_color);

    // ── Pulso de vida ────────────────────────────────────

    public void SetHeartbeat(bool enabled)
    {
        _heartbeatEnabled = enabled;
        if (enabled && IsConnected) StartHeartbeat();
        else StopHeartbeat();
    }

    private void StartHeartbeat()
    {
        if (!_heartbeatEnabled) return;
        _heartbeat ??= new Timer(_ => _ = HeartbeatAsync(), null, HeartbeatIntervalMs, HeartbeatIntervalMs);
    }

    private void StopHeartbeat()
    {
        _heartbeat?.Dispose();
        _heartbeat = null;
    }

    private async Task HeartbeatAsync()
    {
        // Si hay una orden en curso, esa misma sirve de prueba de vida
        if (!await _lock.WaitAsync(0)) return;
        try
        {
            if (_client is null) return;
            var coils = await _client.ReadCoilsAsync(_barrier.SlaveId, _barrier.CoilAddress, 1, CancellationToken.None);
            var answered = coils != null || _client.LastException != 0;
            RegisterResult(answered);
        }
        catch
        {
            RegisterResult(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    // ── Internos ─────────────────────────────────────────

    private async Task RunAsync(string action, Func<ModbusClient, Task<bool>> operation)
    {
        await _lock.WaitAsync();
        try
        {
            if (_client is null || _channel?.IsOpen != true)
                throw new InvalidOperationException("Módulo Modbus no conectado");

            bool ok;
            try { ok = await operation(_client); }
            catch (Exception ex) when (ex is not InvalidOperationException) { ok = false; }

            RegisterResult(ok, immediate: !ok);
            if (!ok)
            {
                var detail = _client.LastException != 0 ? $" (excepción Modbus {_client.LastException})" : " (sin respuesta)";
                var msg = $"No se pudo {action}{detail}";
                ErrorOccurred?.Invoke(this, msg);
                throw new InvalidOperationException(msg);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private void RegisterResult(bool ok, bool immediate = false)
    {
        if (ok)
        {
            _failures = 0;
            SetHealthy(true);
            return;
        }

        _failures++;
        if (immediate || _failures >= FailuresBeforeUnhealthy)
            SetHealthy(false);
    }

    private void SetHealthy(bool healthy)
    {
        if (_healthy == healthy) return;
        _healthy = healthy;
        HealthChanged?.Invoke(this, healthy);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopHeartbeat();
        _channel?.Dispose();
        _lock.Dispose();
    }
}
