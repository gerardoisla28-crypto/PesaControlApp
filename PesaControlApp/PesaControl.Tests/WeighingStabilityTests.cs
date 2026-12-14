using PesaControl.Core.Models;
using PesaControl.Core.Services;
using Xunit;

namespace PesaControl.Tests;

public class WeighingStabilityTests
{
    private sealed class FakeProtocol : IWeighingProtocol
    {
        public string Name => "Prueba";
        public bool IsConnected => true;
        public event EventHandler<WeightReading>? WeightChanged;
        public event EventHandler<bool>? ConnectionStatusChanged { add { } remove { } }
        public event EventHandler<string>? ErrorOccurred { add { } remove { } }
        public Task ConnectAsync(CommunicationConfig config) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<WeightReading> ReadWeightAsync() => Task.FromResult(new WeightReading());
        public Task<bool> TareAsync() => Task.FromResult(true);
        public Task<bool> ZeroAsync() => Task.FromResult(true);

        public void Send(decimal kg, bool stableFlag = true)
            => WeightChanged?.Invoke(this, new WeightReading { Value = kg, IsStable = stableFlag, Timestamp = DateTime.Now, RawData = kg.ToString() });
    }

    private static (FakeProtocol, WeighingService) Create(decimal toleranceKg, decimal seconds)
    {
        var protocol = new FakeProtocol();
        var service = new WeighingService(protocol, new CommunicationConfig
        {
            Type = ProtocolType.AsciiCfg,
            StabilityToleranceKg = toleranceKg,
            StabilitySeconds = seconds
        });
        return (protocol, service);
    }

    [Fact]
    public async Task Peso_dentro_de_la_tolerancia_el_tiempo_pedido_queda_estable()
    {
        var (scale, service) = Create(toleranceKg: 20, seconds: 0.3m);

        scale.Send(12_340);
        scale.Send(12_360); // una división de 20 kg arriba: sigue dentro de la banda
        Assert.False(service.IsStable);

        await Task.Delay(350);
        scale.Send(12_340);
        Assert.True(service.IsStable);
    }

    [Fact]
    public async Task Un_salto_mayor_a_la_tolerancia_reinicia_la_espera()
    {
        var (scale, service) = Create(toleranceKg: 10, seconds: 0.3m);

        scale.Send(5_000);
        await Task.Delay(350);
        scale.Send(5_000);
        Assert.True(service.IsStable);

        scale.Send(5_200); // el camión se movió
        Assert.False(service.IsStable);
        scale.Send(5_200);
        Assert.False(service.IsStable);

        await Task.Delay(350);
        scale.Send(5_205);
        Assert.True(service.IsStable);
    }

    [Fact]
    public async Task Si_el_visor_dice_inestable_no_se_da_por_estable()
    {
        var (scale, service) = Create(toleranceKg: 10, seconds: 0.1m);

        scale.Send(8_000, stableFlag: false);
        await Task.Delay(150);
        scale.Send(8_000, stableFlag: false);
        Assert.False(service.IsStable);

        scale.Send(8_000, stableFlag: true);
        Assert.True(service.IsStable);
    }

    [Fact]
    public void Con_cero_segundos_manda_solo_el_visor()
    {
        var (scale, service) = Create(toleranceKg: 0, seconds: 0);

        scale.Send(1_000);
        Assert.True(service.IsStable);
        scale.Send(3_000);
        Assert.True(service.IsStable);
    }

    [Theory]
    [InlineData("20;1.5", 20, 1.5)]
    [InlineData("0;0", 0, 0)]
    [InlineData("basura", 10, 1)]
    [InlineData("-5;1", 10, 1)]
    [InlineData("10;99", 10, 1)]
    [InlineData(null, 10, 1)]
    public void Lee_la_configuracion_guardada(string? text, decimal tol, decimal secs)
    {
        var parsed = StabilityDefaults.Parse(text);
        Assert.Equal(tol, parsed.ToleranceKg);
        Assert.Equal(secs, parsed.Seconds);
        Assert.Equal(parsed, StabilityDefaults.Parse(StabilityDefaults.Format(parsed.ToleranceKg, parsed.Seconds)));
    }

    [Fact]
    public async Task El_protocolo_ascii_informa_la_trama_cruda()
    {
        // Visor ASCII simulado por TCP que transmite en continuo.
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            for (var i = 0; i < 20; i++)
            {
                await stream.WriteAsync("ST,GS,   12340 kg\r\n"u8.ToArray());
                await Task.Delay(50);
            }
        });

        var protocol = new ConfigurableAsciiProtocol(tcp: true);
        var received = new List<RawTraffic>();
        protocol.RawTraffic += (_, t) => { lock (received) received.Add(t); };
        var readings = new List<WeightReading>();
        protocol.WeightChanged += (_, r) => { lock (readings) readings.Add(r); };

        await protocol.ConnectAsync(new CommunicationConfig
        {
            Type = ProtocolType.AsciiTcpCfg,
            IpAddress = "127.0.0.1",
            TcpPort = port,
            Options = new ProtocolOptions { Terminator = "\\n" }
        });
        await Task.Delay(600);
        await protocol.DisconnectAsync();
        listener.Stop();

        lock (received)
        {
            Assert.NotEmpty(received);
            Assert.All(received, t => Assert.False(t.Sent));
            var text = string.Concat(received.Select(t => System.Text.Encoding.ASCII.GetString(t.Data)));
            Assert.Contains("ST,GS,   12340 kg", text);
        }
        lock (readings) Assert.Contains(readings, r => r.Value == 12340m);
    }
}
