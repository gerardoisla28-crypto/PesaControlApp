using PesaControl.Core.Models;
using PesaControl.Core.Services;

namespace PesaControl.Tests;

public class AccessFlowControllerTests
{
    private static readonly DateTime T0 = new(2026, 11, 27, 8, 0, 0);

    private sealed class FakeOutputs : IAccessOutputs
    {
        public bool HasBarrier { get; set; } = true;
        public bool HasTrafficLight { get; set; } = true;
        public bool IsHealthy { get; set; } = true;
        public bool FailLight { get; set; }
        public bool FailBarrier { get; set; }

        public TrafficLightColor? Light { get; private set; }
        public bool? BarrierOpen { get; private set; }
        public List<string> Log { get; } = [];

        public Task<bool> SetLightAsync(TrafficLightColor color)
        {
            Log.Add($"light:{color}");
            if (FailLight) return Task.FromResult(false);
            Light = color;
            return Task.FromResult(true);
        }

        public Task<bool> SetBarrierAsync(bool open)
        {
            Log.Add(open ? "open" : "close");
            if (FailBarrier) return Task.FromResult(false);
            BarrierOpen = open;
            return Task.FromResult(true);
        }
    }

    private static AccessAutomationSettings Enabled(Action<AccessAutomationSettings>? tweak = null)
    {
        var s = new AccessAutomationSettings { Enabled = true, VehicleThresholdKg = 500, CloseDelaySeconds = 5 };
        tweak?.Invoke(s);
        return s;
    }

    private static async Task<(AccessFlowController c, FakeOutputs o)> StartAsync(AccessAutomationSettings? settings = null)
    {
        var o = new FakeOutputs();
        var c = new AccessFlowController(o);
        await c.ApplySettingsAsync(settings ?? Enabled(), T0);
        await c.UpdateAsync(new ScaleSnapshot(0, true), T0);
        return (c, o);
    }

    private static ScaleSnapshot Kg(decimal kg) => new(kg, true);

    [Fact]
    public async Task Disabled_never_touches_the_equipment()
    {
        var o = new FakeOutputs();
        var c = new AccessFlowController(o);

        await c.UpdateAsync(Kg(20000), T0);
        await c.NotifyWeighingSavedAsync(WeighingStage.Entry);
        await c.UpdateAsync(Kg(0), T0.AddMinutes(1));

        Assert.Equal(AccessFlowState.Disabled, c.State);
        Assert.Empty(o.Log);
    }

    [Fact]
    public async Task Full_entry_cycle_red_on_scale_green_and_open_after_saving_close_when_empty()
    {
        var (c, o) = await StartAsync();
        Assert.Equal(AccessFlowState.Idle, c.State);
        Assert.Equal(TrafficLightColor.Green, o.Light);

        // Sube el camión
        await c.UpdateAsync(Kg(18000), T0.AddSeconds(1));
        Assert.Equal(AccessFlowState.Occupied, c.State);
        Assert.Equal(TrafficLightColor.Red, o.Light);
        Assert.Null(o.BarrierOpen);

        // Se guarda la pesada de entrada
        await c.NotifyWeighingSavedAsync(WeighingStage.Entry);
        Assert.Equal(AccessFlowState.Released, c.State);
        Assert.Equal(TrafficLightColor.Green, o.Light);
        Assert.True(o.BarrierOpen);

        // Baja de la báscula: no se cierra antes de la espera configurada
        await c.UpdateAsync(Kg(0), T0.AddSeconds(10));
        await c.UpdateAsync(Kg(0), T0.AddSeconds(14));
        Assert.True(o.BarrierOpen);
        Assert.Equal(AccessFlowState.Released, c.State);

        await c.UpdateAsync(Kg(0), T0.AddSeconds(15));
        Assert.False(o.BarrierOpen);
        Assert.Equal(AccessFlowState.Idle, c.State);
        Assert.Equal(TrafficLightColor.Green, o.Light);
    }

    [Fact]
    public async Task Barrier_never_closes_while_there_is_weight_on_the_scale()
    {
        var (c, o) = await StartAsync();
        await c.UpdateAsync(Kg(18000), T0.AddSeconds(1));
        await c.NotifyWeighingSavedAsync(WeighingStage.Exit);

        for (var i = 2; i < 600; i += 5)
            await c.UpdateAsync(Kg(18000), T0.AddSeconds(i));

        Assert.True(o.BarrierOpen);
        Assert.DoesNotContain("close", o.Log);
    }

    [Fact]
    public async Task Empty_timer_restarts_if_weight_comes_back()
    {
        var (c, o) = await StartAsync();
        await c.UpdateAsync(Kg(18000), T0.AddSeconds(1));
        await c.NotifyWeighingSavedAsync(WeighingStage.Entry);

        await c.UpdateAsync(Kg(0), T0.AddSeconds(10));
        await c.UpdateAsync(Kg(900), T0.AddSeconds(13));   // rueda trasera todavía encima
        await c.UpdateAsync(Kg(0), T0.AddSeconds(14));
        await c.UpdateAsync(Kg(0), T0.AddSeconds(18));
        Assert.True(o.BarrierOpen);

        await c.UpdateAsync(Kg(0), T0.AddSeconds(19));
        Assert.False(o.BarrierOpen);
    }

    [Fact]
    public async Task Red_idle_light_when_configured()
    {
        var (c, o) = await StartAsync(Enabled(s => s.IdleLightGreen = false));
        Assert.Equal(AccessFlowState.Idle, c.State);
        Assert.Equal(TrafficLightColor.Red, o.Light);
    }

    [Fact]
    public async Task Without_open_on_entry_light_goes_green_but_barrier_stays()
    {
        var (c, o) = await StartAsync(Enabled(s => s.OpenBarrierOnEntry = false));
        await c.UpdateAsync(Kg(18000), T0.AddSeconds(1));
        await c.NotifyWeighingSavedAsync(WeighingStage.Entry);

        Assert.Equal(AccessFlowState.Released, c.State);
        Assert.Equal(TrafficLightColor.Green, o.Light);
        Assert.DoesNotContain("open", o.Log);
    }

    [Fact]
    public async Task Scale_disconnected_goes_red_and_does_not_open_after_saving()
    {
        var (c, o) = await StartAsync();
        await c.UpdateAsync(new ScaleSnapshot(0, Connected: false), T0.AddSeconds(1));
        Assert.Equal(AccessFlowState.Fault, c.State);
        Assert.Equal(TrafficLightColor.Red, o.Light);

        await c.NotifyWeighingSavedAsync(WeighingStage.Entry);
        Assert.Equal(AccessFlowState.Fault, c.State);
        Assert.DoesNotContain("open", o.Log);
        Assert.Equal(TrafficLightColor.Red, o.Light);
    }

    [Fact]
    public async Task Fault_does_not_close_an_open_barrier_and_recovery_resumes()
    {
        var (c, o) = await StartAsync();
        await c.UpdateAsync(Kg(18000), T0.AddSeconds(1));
        await c.NotifyWeighingSavedAsync(WeighingStage.Entry);

        await c.UpdateAsync(new ScaleSnapshot(0, false), T0.AddSeconds(2));
        await c.UpdateAsync(new ScaleSnapshot(0, false), T0.AddSeconds(60));
        Assert.Equal(AccessFlowState.Fault, c.State);
        Assert.Equal(TrafficLightColor.Red, o.Light);
        Assert.True(o.BarrierOpen);

        // Vuelve la báscula: vacía, espera y cierra
        await c.UpdateAsync(Kg(0), T0.AddSeconds(61));
        Assert.Equal(AccessFlowState.Released, c.State);
        Assert.True(o.BarrierOpen);
        await c.UpdateAsync(Kg(0), T0.AddSeconds(66));
        Assert.False(o.BarrierOpen);
        Assert.Equal(AccessFlowState.Idle, c.State);
        Assert.Equal(TrafficLightColor.Green, o.Light);
    }

    [Fact]
    public async Task Unhealthy_device_is_a_fault()
    {
        var (c, o) = await StartAsync();
        o.IsHealthy = false;
        await c.UpdateAsync(Kg(0), T0.AddSeconds(1));
        Assert.Equal(AccessFlowState.Fault, c.State);

        o.IsHealthy = true;
        await c.UpdateAsync(Kg(0), T0.AddSeconds(2));
        Assert.Equal(AccessFlowState.Idle, c.State);
    }

    [Fact]
    public async Task Barrier_that_does_not_respond_on_open_is_a_fault_with_red_light()
    {
        var (c, o) = await StartAsync();
        await c.UpdateAsync(Kg(18000), T0.AddSeconds(1));
        o.FailBarrier = true;

        await c.NotifyWeighingSavedAsync(WeighingStage.Entry);

        Assert.Equal(AccessFlowState.Fault, c.State);
        Assert.Equal(TrafficLightColor.Red, o.Light);
        Assert.Contains("barrera no respondió", c.StatusText);
    }

    [Fact]
    public async Task Failed_light_command_is_retried_on_next_update()
    {
        var (c, o) = await StartAsync();
        o.FailLight = true;
        await c.UpdateAsync(Kg(18000), T0.AddSeconds(1));
        Assert.Equal(TrafficLightColor.Green, o.Light); // no llegó el rojo

        o.FailLight = false;
        await c.UpdateAsync(Kg(18000), T0.AddSeconds(2));
        Assert.Equal(TrafficLightColor.Red, o.Light);
    }

    [Fact]
    public async Task Light_is_not_resent_when_nothing_changes_but_is_after_invalidate()
    {
        var (c, o) = await StartAsync();
        var before = o.Log.Count;
        await c.UpdateAsync(Kg(0), T0.AddSeconds(1));
        await c.UpdateAsync(Kg(0), T0.AddSeconds(2));
        Assert.Equal(before, o.Log.Count);

        c.InvalidateOutputs();
        await c.UpdateAsync(Kg(0), T0.AddSeconds(3));
        Assert.Equal("light:Green", o.Log[^1]);
    }

    [Fact]
    public async Task Manual_open_releases_and_manual_close_on_loaded_scale_is_occupied()
    {
        var (c, o) = await StartAsync();
        await c.UpdateAsync(Kg(18000), T0.AddSeconds(1));

        await c.NotifyManualBarrierAsync(true);
        Assert.Equal(AccessFlowState.Released, c.State);
        Assert.Equal(TrafficLightColor.Green, o.Light);

        await c.NotifyManualBarrierAsync(false);
        Assert.Equal(AccessFlowState.Occupied, c.State);
        Assert.Equal(TrafficLightColor.Red, o.Light);
    }

    [Fact]
    public async Task Safe_state_goes_red_and_closes_only_with_empty_scale()
    {
        var (c, o) = await StartAsync();
        await c.UpdateAsync(Kg(18000), T0.AddSeconds(1));
        await c.NotifyWeighingSavedAsync(WeighingStage.Entry);

        await c.EnterSafeStateAsync();
        Assert.Equal(TrafficLightColor.Red, o.Light);
        Assert.True(o.BarrierOpen); // camión todavía encima: no se baja la barrera

        var (c2, o2) = await StartAsync();
        await c2.UpdateAsync(Kg(18000), T0.AddSeconds(1));
        await c2.NotifyWeighingSavedAsync(WeighingStage.Entry);
        await c2.UpdateAsync(Kg(0), T0.AddSeconds(2));

        await c2.EnterSafeStateAsync();
        Assert.Equal(TrafficLightColor.Red, o2.Light);
        Assert.False(o2.BarrierOpen);
    }

    [Fact]
    public async Task Threshold_is_never_below_minimum()
    {
        var (c, o) = await StartAsync(Enabled(s => s.VehicleThresholdKg = 0));
        await c.UpdateAsync(Kg(10), T0.AddSeconds(1)); // ruido de la báscula vacía
        Assert.Equal(AccessFlowState.Idle, c.State);
        Assert.Equal(AccessAutomationSettings.MinThresholdKg, c.Settings.VehicleThresholdKg);
    }

    [Fact]
    public async Task Without_traffic_light_only_the_barrier_is_used()
    {
        var o = new FakeOutputs { HasTrafficLight = false };
        var c = new AccessFlowController(o);
        await c.ApplySettingsAsync(Enabled(), T0);
        await c.UpdateAsync(Kg(18000), T0);
        await c.NotifyWeighingSavedAsync(WeighingStage.Entry);

        Assert.True(o.BarrierOpen);
        Assert.DoesNotContain(o.Log, l => l.StartsWith("light"));
    }
}
