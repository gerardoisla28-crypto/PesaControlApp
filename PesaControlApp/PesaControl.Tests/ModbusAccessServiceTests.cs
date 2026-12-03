using System.Net;
using System.Net.Sockets;
using PesaControl.Core.Models;
using PesaControl.Core.Services;

namespace PesaControl.Tests;

/// <summary>Módulo Modbus TCP de mentira (FC 01, 05 y 06) para probar el servicio de acceso sin hardware.</summary>
internal sealed class FakeModbusTcpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    public bool[] Coils { get; } = new bool[16];
    public ushort[] Registers { get; } = new ushort[16];
    public List<string> Writes { get; } = [];
    public byte Unit { get; set; } = 1;
    /// <summary>Simula un módulo que dejó de contestar.</summary>
    public bool Silent { get; set; }
    /// <summary>Si en algún momento rojo y verde estuvieron encendidos a la vez (bobinas 2 y 3).</summary>
    public bool RedAndGreenTogether { get; private set; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public FakeModbusTcpServer()
    {
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        var stream = client.GetStream();
        var header = new byte[7];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(header, _cts.Token);
                var length = (header[4] << 8) | header[5];
                var pdu = new byte[length - 1];
                await stream.ReadExactlyAsync(pdu, _cts.Token);

                if (Silent || header[6] != Unit) continue;

                var response = Handle(pdu);
                var adu = new byte[7 + response.Length];
                Array.Copy(header, adu, 4);
                adu[4] = (byte)((response.Length + 1) >> 8);
                adu[5] = (byte)(response.Length + 1);
                adu[6] = header[6];
                response.CopyTo(adu, 7);
                await stream.WriteAsync(adu, _cts.Token);
            }
        }
        catch { /* conexión cerrada */ }
    }

    private byte[] Handle(byte[] pdu)
    {
        var address = (pdu[1] << 8) | pdu[2];
        lock (Writes)
        {
            switch (pdu[0])
            {
                case 0x01:
                {
                    var count = (pdu[3] << 8) | pdu[4];
                    var bytes = (count + 7) / 8;
                    var resp = new byte[2 + bytes];
                    resp[0] = 0x01;
                    resp[1] = (byte)bytes;
                    for (var i = 0; i < count; i++)
                        if (address + i < Coils.Length && Coils[address + i])
                            resp[2 + i / 8] |= (byte)(1 << (i % 8));
                    return resp;
                }
                case 0x05:
                    if (address >= Coils.Length) return [0x85, 0x02];
                    Coils[address] = pdu[3] == 0xFF;
                    Writes.Add($"coil{address}={(Coils[address] ? 1 : 0)}");
                    if (Coils[2] && Coils[3]) RedAndGreenTogether = true;
                    return pdu;
                case 0x06:
                    if (address >= Registers.Length) return [0x86, 0x02];
                    Registers[address] = (ushort)((pdu[3] << 8) | pdu[4]);
                    Writes.Add($"reg{address}={Registers[address]}");
                    return pdu;
                default:
                    return [(byte)(pdu[0] | 0x80), 0x01];
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try { await _loop; } catch { }
        _cts.Dispose();
    }
}

public class ModbusAccessServiceTests
{
    private static (BarrierConfig b, TrafficLightConfig t) Configs(int port, Action<BarrierConfig, TrafficLightConfig>? tweak = null)
    {
        var b = new BarrierConfig
        {
            Name = "Modbus (Barrera)", ConnectionType = DeviceConnectionType.ModbusTCP,
            IpAddress = "127.0.0.1", TcpPort = port, SlaveId = 1, CoilAddress = 0, CloseCoilAddress = 1
        };
        var t = new TrafficLightConfig
        {
            Name = "Modbus (Semáforo)", ConnectionType = DeviceConnectionType.ModbusTCP,
            IpAddress = "127.0.0.1", TcpPort = port, SlaveId = 1,
            OutputMode = TrafficLightOutputMode.Coils, RedCoilAddress = 2, GreenCoilAddress = 3
        };
        tweak?.Invoke(b, t);
        return (b, t);
    }

    private static async Task<ModbusAccessService> ConnectAsync(BarrierConfig b, TrafficLightConfig t)
    {
        var svc = new ModbusAccessService();
        svc.SetHeartbeat(false);
        svc.SetBarrierConfig(b);
        svc.SetTrafficLightConfig(t);
        await ((IBarrierService)svc).ConnectAsync(b);
        await ((ITrafficLightService)svc).ConnectAsync(t);
        return svc;
    }

    [Fact]
    public async Task Held_barrier_uses_one_coil_and_status_reads_it()
    {
        await using var server = new FakeModbusTcpServer();
        var (b, t) = Configs(server.Port);
        using var svc = await ConnectAsync(b, t);

        await svc.OpenAsync();
        Assert.True(server.Coils[0]);
        Assert.True(await svc.GetStatusAsync());

        await svc.CloseAsync();
        Assert.False(server.Coils[0]);
        Assert.False(await svc.GetStatusAsync());
        Assert.True(svc.IsHealthy);
    }

    [Fact]
    public async Task Pulse_barrier_pulses_open_or_close_coil_and_leaves_both_off()
    {
        await using var server = new FakeModbusTcpServer();
        var (b, t) = Configs(server.Port, (b, _) => b.PulseMs = 50);
        using var svc = await ConnectAsync(b, t);

        await svc.OpenAsync();
        Assert.Equal(["coil1=0", "coil0=1", "coil0=0"], server.Writes);
        Assert.True(await svc.GetStatusAsync());

        server.Writes.Clear();
        await svc.CloseAsync();
        Assert.Equal(["coil0=0", "coil1=1", "coil1=0"], server.Writes);
        Assert.False(await svc.GetStatusAsync());
        Assert.False(server.Coils[0] || server.Coils[1]);
    }

    [Fact]
    public async Task Coil_light_never_has_red_and_green_on_together()
    {
        await using var server = new FakeModbusTcpServer();
        var (b, t) = Configs(server.Port);
        using var svc = await ConnectAsync(b, t);

        await svc.SetColorAsync(TrafficLightColor.Green);
        await svc.SetColorAsync(TrafficLightColor.Red);
        await svc.SetColorAsync(TrafficLightColor.Green);
        Assert.True(server.Coils[3]);
        Assert.False(server.Coils[2]);

        await svc.SetColorAsync(TrafficLightColor.Off);
        Assert.False(server.Coils[2] || server.Coils[3]);
        Assert.False(server.RedAndGreenTogether);
    }

    [Fact]
    public async Task Register_light_writes_configured_values()
    {
        await using var server = new FakeModbusTcpServer();
        var (b, t) = Configs(server.Port, (_, t) =>
        {
            t.OutputMode = TrafficLightOutputMode.Register;
            t.RegisterAddress = 5;
            t.RedValue = 11;
            t.GreenValue = 22;
        });
        using var svc = await ConnectAsync(b, t);

        await svc.SetColorAsync(TrafficLightColor.Red);
        Assert.Equal(11, server.Registers[5]);
        await svc.SetColorAsync(TrafficLightColor.Green);
        Assert.Equal(22, server.Registers[5]);
    }

    [Fact]
    public async Task Connect_fails_when_no_module_answers()
    {
        await using var server = new FakeModbusTcpServer { Silent = true };
        var (b, t) = Configs(server.Port);
        var svc = new ModbusAccessService();
        svc.SetBarrierConfig(b);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ((IBarrierService)svc).ConnectAsync(b));
        Assert.Contains("no responde", ex.Message);
        Assert.False(svc.IsConnected);
    }

    [Fact]
    public async Task Command_without_answer_throws_and_marks_unhealthy()
    {
        await using var server = new FakeModbusTcpServer();
        var (b, t) = Configs(server.Port);
        using var svc = await ConnectAsync(b, t);
        var changes = new List<bool>();
        svc.HealthChanged += (_, h) => changes.Add(h);

        server.Silent = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.SetColorAsync(TrafficLightColor.Red));
        Assert.False(svc.IsHealthy);
        Assert.Equal([false], changes);

        server.Silent = false;
        await svc.SetColorAsync(TrafficLightColor.Red);
        Assert.True(svc.IsHealthy);
    }

    [Fact]
    public async Task Shared_connection_closes_only_after_both_disconnect()
    {
        await using var server = new FakeModbusTcpServer();
        var (b, t) = Configs(server.Port);
        using var svc = await ConnectAsync(b, t);

        await svc.DisconnectAsync();
        Assert.True(svc.IsConnected);
        await svc.DisconnectAsync();
        Assert.False(svc.IsConnected);
    }
}
