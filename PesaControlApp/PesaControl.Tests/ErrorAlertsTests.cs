using PesaControl.Core.Services;

namespace PesaControl.Tests;

/// <summary>Los errores registrados llegan a la franja de avisos con pasos a seguir.</summary>
public class ErrorAlertsTests
{
    [Fact]
    public void DeviceError_is_published_with_area_and_source()
    {
        var received = new List<AppLogEntry>();
        void Handler(AppLogEntry e) => received.Add(e);
        AppLog.Logged += Handler;
        try
        {
            var marker = Guid.NewGuid().ToString("N");
            AppLog.DeviceError("Báscula", "Báscula 1", $"Sin datos {marker}");

            var entry = Assert.Single(received, e => e.Message.Contains(marker));
            Assert.Equal(AppLogLevel.Error, entry.Level);
            Assert.Equal("Báscula", entry.Area);
            Assert.Equal("Báscula 1", entry.Source);
        }
        finally
        {
            AppLog.Logged -= Handler;
        }
    }

    [Fact]
    public void Repeated_error_is_still_published_every_time()
    {
        var count = 0;
        var marker = Guid.NewGuid().ToString("N");
        void Handler(AppLogEntry e) { if (e.Message == marker) count++; }
        AppLog.Logged += Handler;
        try
        {
            AppLog.Error("Cámaras", marker);
            AppLog.Error("Cámaras", marker);
            Assert.Equal(2, count);
        }
        finally
        {
            AppLog.Logged -= Handler;
        }
    }

    [Fact]
    public void A_failing_listener_does_not_break_the_caller()
    {
        void Throwing(AppLogEntry _) => throw new InvalidOperationException("boom");
        AppLog.Logged += Throwing;
        try
        {
            AppLog.Warning("Pruebas", "no debe lanzar");
        }
        finally
        {
            AppLog.Logged -= Throwing;
        }
    }

    [Theory]
    [InlineData("Báscula", "Acceso denegado al puerto COM3", "puerto COM")]
    [InlineData("Báscula", "Tiempo de espera agotado", "indicador")]
    [InlineData("Barrera", "No responde", "semáforo queda en rojo")]
    [InlineData("Automatización de acceso", "Modo seguro: equipo sin respuesta", "semáforo queda en rojo")]
    [InlineData("Cámaras", "RTSP timeout", "cámara")]
    [InlineData("DVR", "401", "DVR")]
    [InlineData("Fotos", "Disco lleno", "carpeta de fotos")]
    [InlineData("Base de datos", "database is locked", "espacio libre")]
    public void Each_area_gets_specific_steps_and_ends_with_support(string area, string message, string expected)
    {
        var steps = TroubleshootingGuide.StepsFor(area, message);

        Assert.True(steps.Count >= 2);
        Assert.Contains(steps, s => s.Contains(expected, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(TroubleshootingGuide.CallSupport, steps[^1]);
    }

    [Fact]
    public void Word_completar_is_not_mistaken_for_a_COM_port()
    {
        var steps = TroubleshootingGuide.StepsFor("Báscula", "No se pudo completar la lectura");
        Assert.DoesNotContain(steps, s => s.Contains("otro programa"));
    }

    [Fact]
    public void Unknown_area_still_gets_generic_steps()
    {
        var steps = TroubleshootingGuide.StepsFor("Programa", "Error inesperado");
        Assert.Equal(TroubleshootingGuide.CallSupport, steps[^1]);
        Assert.True(steps.Count >= 2);
    }
}
