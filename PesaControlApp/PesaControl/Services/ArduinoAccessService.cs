using System.IO.Ports;
using PesaControl.Core.Models;
using PesaControl.Core.Services;

namespace PesaControl.UI.Services;

/// <summary>
/// Barrera y semáforo en una placa Arduino con el sketch <c>arduino_access_control.ino</c>, por un solo puerto serie.
/// Con el sketch nuevo (CAPS responde <c>WDT=1</c>) arma el vigilante del Arduino: si deja de recibir el pulso
/// de vida de la app, el propio Arduino pone el semáforo en rojo.
/// </summary>
public class ArduinoAccessService : IBarrierService, ITrafficLightService, IAccessDeviceInfo, IAccessDeviceHealth, IDisposable
{
    private const int HeartbeatIntervalMs = 2000;
    /// <summary>Segundos sin noticias de la app tras los que el Arduino pasa a rojo solo.</summary>
    private const int WatchdogSeconds = 8;
    private const int FailuresBeforeUnhealthy = 2;

    /// <summary>Salidas que el equipo dijo tener (se llena al conectar).</summary>
    public bool HasBarrier { get; private set; } = true;
    public bool HasTrafficLight { get; private set; } = true;

    /// <summary>El sketch admite PING y WDT (vigilante propio).</summary>
    public bool SupportsWatchdog { get; private set; }

    private SerialPort? _serial;
    private BarrierConfig? _barrierConfig;
    private TrafficLightConfig? _trafficLightConfig;
    private TrafficLightColor _currentColor = TrafficLightColor.Off;
    private int _connectCount;
    private readonly SemaphoreSlim _serialLock = new(1, 1);
    private Timer? _heartbeat;
    private bool _heartbeatEnabled; // lo enciende la automatización del pesaje
    private bool _watchdogArmed;
    private int _failures;
    private bool _healthy;
    private bool _disposed;

    public string Name => _barrierConfig?.Name ?? _trafficLightConfig?.Name ?? "Arduino";
    public bool IsConnected => _serial?.IsOpen == true;
    public bool IsHealthy => IsConnected && _healthy;

    public event EventHandler<bool>? ConnectionStatusChanged;
    public event EventHandler<string>? ErrorOccurred;
    public event EventHandler<bool>? HealthChanged;
    public event EventHandler? OutputsReset;

    public void SetBarrierConfig(BarrierConfig config) => _barrierConfig = config;
    public void SetTrafficLightConfig(TrafficLightConfig config) => _trafficLightConfig = config;

    // --- IBarrierService ---
    async Task IBarrierService.ConnectAsync(BarrierConfig config)
    {
        _barrierConfig = config;
        await ConnectInternalAsync(config.PortName, config.BaudRate);
    }

    public async Task<bool> GetStatusAsync()
    {
        // Sin barrera instalada no hay nada que consultar
        if (!HasBarrier)
        {
            EnsureOpen();
            return false;
        }

        var response = await QueryAsync("STATUS", "OPEN", "CLOSE");
        return response?.StartsWith("OPEN", StringComparison.OrdinalIgnoreCase) == true;
    }

    public async Task OpenAsync()
    {
        await SendCommandAsync("OPEN");
    }

    public async Task CloseAsync()
    {
        await SendCommandAsync("CLOSE");
    }

    // --- ITrafficLightService ---
    async Task ITrafficLightService.ConnectAsync(TrafficLightConfig config)
    {
        _trafficLightConfig = config;
        await ConnectInternalAsync(config.PortName, config.BaudRate);
    }

    public async Task SetColorAsync(TrafficLightColor color)
    {
        if (!HasTrafficLight) { _currentColor = color; return; }

        var cmd = color switch
        {
            TrafficLightColor.Red => "RED",
            TrafficLightColor.Yellow => "YEL",
            TrafficLightColor.Green => "GRN",
            _ => "OFF"
        };
        await SendCommandAsync(cmd);
        _currentColor = color;
    }

    public async Task<TrafficLightColor> GetColorAsync()
    {
        if (!HasTrafficLight)
        {
            EnsureOpen();
            return TrafficLightColor.Off;
        }

        var response = (await QueryAsync("COLOR", "RED", "GRN", "GREEN", "OFF"))?.ToUpperInvariant();
        return response switch
        {
            "RED" => TrafficLightColor.Red,
            "GRN" or "GREEN" => TrafficLightColor.Green,
            _ => TrafficLightColor.Off
        };
    }

    // --- Pulso de vida ---
    public void SetHeartbeat(bool enabled)
    {
        _heartbeatEnabled = enabled;
        if (enabled && IsConnected)
        {
            StartHeartbeat();
        }
        else
        {
            StopHeartbeat();
            if (_watchdogArmed) _ = DisarmWatchdogAsync();
        }
    }

    private void StartHeartbeat()
    {
        if (!_heartbeatEnabled) return;
        _heartbeat ??= new Timer(_ => _ = HeartbeatAsync(), null, 200, HeartbeatIntervalMs);
    }

    private void StopHeartbeat()
    {
        _heartbeat?.Dispose();
        _heartbeat = null;
    }

    private async Task HeartbeatAsync()
    {
        // Si hay una orden en curso se espera a la siguiente vuelta
        if (!await _serialLock.WaitAsync(0)) return;
        try
        {
            var serial = _serial;
            if (serial?.IsOpen != true) return;

            var ok = await Task.Run(() =>
            {
                if (SupportsWatchdog)
                {
                    if (!_watchdogArmed)
                    {
                        serial.WriteLine($"WDT {WatchdogSeconds}");
                        if (ReadResponse(serial, "WDT") == null) return false;
                        _watchdogArmed = true;
                    }
                    serial.DiscardInBuffer();
                    serial.WriteLine("PING");
                    var pong = ReadResponse(serial, "PONG");
                    if (pong?.Contains("RED", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        _currentColor = TrafficLightColor.Red;
                        OutputsReset?.Invoke(this, EventArgs.Empty);
                    }
                    return pong != null;
                }

                // Sketch antiguo: basta con que conteste a una consulta
                serial.DiscardInBuffer();
                if (HasBarrier)
                {
                    serial.WriteLine("STATUS");
                    return ReadResponse(serial, "OPEN", "CLOSE") != null;
                }
                serial.WriteLine("COLOR");
                return ReadResponse(serial, "RED", "GRN", "OFF") != null;
            });
            RegisterResult(ok);
        }
        catch
        {
            RegisterResult(false);
        }
        finally
        {
            _serialLock.Release();
        }
    }

    private async Task DisarmWatchdogAsync()
    {
        await _serialLock.WaitAsync();
        try
        {
            if (_serial?.IsOpen == true)
            {
                _serial.WriteLine("WDT 0");
                _watchdogArmed = false;
            }
        }
        catch { /* si el puerto ya no está, el vigilante del Arduino actuará solo */ }
        finally
        {
            _serialLock.Release();
        }
    }

    // --- Shared Disconnect ---
    public async Task DisconnectAsync()
    {
        await _serialLock.WaitAsync();
        try
        {
            if (_connectCount > 0)
                _connectCount--;

            if (_connectCount == 0 && _serial?.IsOpen == true)
            {
                StopHeartbeat();
                if (_watchdogArmed)
                {
                    // Desconexión ordenada: el Arduino no debe tomarla por una caída
                    try { _serial.WriteLine("WDT 0"); } catch { }
                    _watchdogArmed = false;
                }
                _serial.Close();
                SetHealthy(false);
                ConnectionStatusChanged?.Invoke(this, false);
            }
        }
        finally
        {
            _serialLock.Release();
        }
    }

    // --- Internal ---
    private async Task ConnectInternalAsync(string portName, int baudRate)
    {
        await _serialLock.WaitAsync();
        try
        {
            if (_connectCount == 0)
            {
                _serial?.Dispose();
                _serial = new SerialPort(portName, baudRate)
                {
                    ReadTimeout = 2000,
                    WriteTimeout = 1000
                };
                _serial.Open();

                // Comprobar que del otro lado hay realmente un equipo y qué salidas tiene
                var serial = _serial;
                try
                {
                    var caps = await Task.Run(() => Handshake(serial));
                    HasBarrier = caps.barrier;
                    HasTrafficLight = caps.light;
                    SupportsWatchdog = caps.watchdog;
                    _watchdogArmed = false;
                }
                catch
                {
                    try { _serial.Close(); } catch { }
                    _serial.Dispose();
                    _serial = null;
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
            ErrorOccurred?.Invoke(this, $"Error al conectar Arduino: {ex.Message}");
            throw;
        }
        finally
        {
            _serialLock.Release();
        }
    }

    /// <summary>
    /// Le pregunta al equipo qué tiene instalado ("CAPS"). Si el sketch es antiguo y no conoce
    /// ese comando, prueba con "STATUS" y asume barrera + semáforo. Si no responde nada, falla.
    /// </summary>
    private static (bool barrier, bool light, bool watchdog) Handshake(SerialPort serial)
    {
        // El Arduino se reinicia al abrir el puerto: darle tiempo a arrancar
        Thread.Sleep(1800);

        var oldTimeout = serial.ReadTimeout;
        serial.ReadTimeout = 1200;
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                serial.DiscardInBuffer();
                serial.WriteLine("CAPS");
                var response = ReadResponse(serial, "CAPS");
                if (response != null)
                {
                    var upper = response.ToUpperInvariant();
                    return (upper.Contains("BARRIER=1"), upper.Contains("LIGHT=1"), upper.Contains("WDT=1"));
                }
            }

            // Sketch antiguo: solo entiende STATUS (barrera + semáforo)
            serial.DiscardInBuffer();
            serial.WriteLine("STATUS");
            var legacy = ReadResponse(serial, "OPEN", "CLOSE");
            if (legacy != null) return (true, true, false);

            throw new InvalidOperationException(
                $"No hay un equipo de control de acceso respondiendo en {serial.PortName}");
        }
        finally
        {
            serial.ReadTimeout = oldTimeout;
        }
    }

    private static string? ReadResponse(SerialPort serial, params string[] prefixes)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(1500);
        var oldTimeout = serial.ReadTimeout;
        serial.ReadTimeout = 1200;
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    var line = serial.ReadLine().Trim();
                    if (prefixes.Any(p => line.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                        return line;
                }
                catch (TimeoutException)
                {
                    return null;
                }
            }
            return null;
        }
        finally
        {
            serial.ReadTimeout = oldTimeout;
        }
    }

    private void EnsureOpen()
    {
        if (_serial?.IsOpen == true) return;
        ErrorOccurred?.Invoke(this, "Arduino no conectado");
        throw new InvalidOperationException("Arduino no conectado");
    }

    private async Task<string?> QueryAsync(string command, params string[] prefixes)
    {
        await _serialLock.WaitAsync();
        try
        {
            EnsureOpen();
            var serial = _serial!;
            string? response;
            try
            {
                response = await Task.Run(() =>
                {
                    serial.DiscardInBuffer();
                    serial.WriteLine(command);
                    return ReadResponse(serial, prefixes);
                });
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                response = null;
            }

            RegisterResult(response != null);
            return response;
        }
        finally
        {
            _serialLock.Release();
        }
    }

    private async Task SendCommandAsync(string command)
    {
        await _serialLock.WaitAsync();
        try
        {
            EnsureOpen();
            try
            {
                _serial!.WriteLine(command);
            }
            catch (Exception ex)
            {
                // Cable suelto o puerto que desapareció: el equipo deja de estar disponible
                RegisterResult(false, immediate: true);
                var msg = $"No se pudo enviar {command} al Arduino: {ex.Message}";
                ErrorOccurred?.Invoke(this, msg);
                throw new InvalidOperationException(msg, ex);
            }
        }
        finally
        {
            _serialLock.Release();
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
        {
            SetHealthy(false);
            // Al volver a contestar habrá que armar de nuevo el vigilante (el Arduino pudo reiniciarse)
            _watchdogArmed = false;
        }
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
        _serial?.Dispose();
        _serialLock.Dispose();
    }
}
