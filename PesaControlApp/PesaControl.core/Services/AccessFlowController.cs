using PesaControl.Core.Models;

namespace PesaControl.Core.Services;

/// <summary>Etapas del flujo automático de acceso.</summary>
public enum AccessFlowState
{
    /// <summary>Automatización apagada: solo mandan los botones.</summary>
    Disabled,
    /// <summary>Báscula libre: semáforo en el color de reposo, barrera cerrada.</summary>
    Idle,
    /// <summary>Hay un vehículo sobre la báscula sin pesar: semáforo en rojo.</summary>
    Occupied,
    /// <summary>Pesaje guardado: semáforo en verde y barrera abierta (si así se configuró) hasta que la báscula quede libre.</summary>
    Released,
    /// <summary>Falla la báscula o el equipo de acceso: semáforo en rojo y la barrera no se mueve sola.</summary>
    Fault
}

public enum WeighingStage
{
    Entry,
    Exit
}

/// <summary>Lo que el controlador necesita del equipo de acceso (barrera y semáforo).</summary>
public interface IAccessOutputs
{
    /// <summary>Hay una barrera conectada e instalada.</summary>
    bool HasBarrier { get; }

    /// <summary>Hay un semáforo conectado e instalado.</summary>
    bool HasTrafficLight { get; }

    /// <summary>El equipo está conectado y responde.</summary>
    bool IsHealthy { get; }

    /// <summary>Devuelve false si la orden no llegó al equipo (nunca lanza).</summary>
    Task<bool> SetLightAsync(TrafficLightColor color);

    /// <summary>Devuelve false si la orden no llegó al equipo (nunca lanza).</summary>
    Task<bool> SetBarrierAsync(bool open);
}

/// <summary>Lectura de la báscula vigilada en un instante.</summary>
public readonly record struct ScaleSnapshot(decimal WeightKg, bool Connected);

/// <summary>
/// Decide el color del semáforo y cuándo abrir o cerrar la barrera durante el pesaje.
///
/// Reglas de seguridad:
/// <list type="bullet">
/// <item>La barrera solo se cierra sola cuando la báscula lleva <see cref="AccessAutomationSettings.CloseDelaySeconds"/> vacía.</item>
/// <item>Si falla la báscula o el equipo de acceso, el semáforo pasa a rojo y la barrera no se abre ni se cierra sola.</item>
/// <item>Un pesaje se guarda siempre, aunque la barrera o el semáforo no respondan.</item>
/// </list>
/// No usa temporizadores propios: quien lo usa llama a <see cref="UpdateAsync"/> periódicamente con la hora actual,
/// lo que permite probarlo sin esperar.
/// </summary>
public sealed class AccessFlowController
{
    private readonly IAccessOutputs _outputs;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private AccessAutomationSettings _settings = new();
    private ScaleSnapshot? _lastScale;
    private DateTime? _emptySince;
    private bool _barrierOpen;
    private TrafficLightColor? _appliedLight;

    public AccessFlowController(IAccessOutputs outputs)
    {
        _outputs = outputs;
    }

    public AccessFlowState State { get; private set; } = AccessFlowState.Disabled;
    public string StatusText { get; private set; } = "Automatización apagada";
    public AccessAutomationSettings Settings => _settings;

    /// <summary>Se dispara en cada cambio de etapa o de mensaje. Puede llegar desde cualquier hilo.</summary>
    public event EventHandler? StateChanged;

    public async Task ApplySettingsAsync(AccessAutomationSettings settings, DateTime now)
    {
        await _gate.WaitAsync();
        try
        {
            _settings = settings.Normalized();
            if (!_settings.Enabled)
            {
                SetState(AccessFlowState.Disabled, "Automatización apagada");
                _appliedLight = null;
                _emptySince = null;
                return;
            }

            // Al encender (o al cambiar la configuración) se vuelve a evaluar desde cero.
            if (State == AccessFlowState.Disabled)
                SetState(AccessFlowState.Fault, "Esperando lectura de la báscula");
            _appliedLight = null;
        }
        finally
        {
            _gate.Release();
        }

        if (_lastScale is { } scale)
            await UpdateAsync(scale, now);
    }

    /// <summary>Llamar periódicamente (p. ej. cada 500 ms) con la lectura de la báscula vigilada.</summary>
    public async Task UpdateAsync(ScaleSnapshot scale, DateTime now)
    {
        await _gate.WaitAsync();
        try
        {
            _lastScale = scale;
            if (!_settings.Enabled) return;

            var fault = FaultReason(scale);
            if (fault != null)
            {
                _emptySince = null;
                if (State != AccessFlowState.Fault || StatusText != fault)
                    SetState(AccessFlowState.Fault, fault);
                await EnsureLightAsync(TrafficLightColor.Red);
                return;
            }

            var occupied = scale.WeightKg >= _settings.VehicleThresholdKg;
            if (occupied) _emptySince = null;
            else _emptySince ??= now;
            var emptyLongEnough = _emptySince is { } since
                && (now - since).TotalSeconds >= _settings.CloseDelaySeconds;

            switch (State)
            {
                case AccessFlowState.Fault:
                case AccessFlowState.Disabled:
                    // Recuperado: se retoma según lo que haya en la báscula. La barrera no se mueve:
                    // se cerrará cuando la báscula quede libre el tiempo configurado.
                    if (occupied)
                        SetState(AccessFlowState.Occupied, "Vehículo en la báscula");
                    else if (_barrierOpen)
                        SetState(AccessFlowState.Released, "Esperando que la báscula quede libre");
                    else
                        SetState(AccessFlowState.Idle, IdleText);
                    break;

                case AccessFlowState.Idle:
                    if (occupied)
                        SetState(AccessFlowState.Occupied, "Vehículo en la báscula");
                    break;

                case AccessFlowState.Occupied:
                    if (emptyLongEnough)
                        await GoIdleAsync();
                    break;

                case AccessFlowState.Released:
                    if (emptyLongEnough)
                        await GoIdleAsync();
                    break;
            }

            await EnsureLightAsync(DesiredLight());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Se llama después de guardar una pesada (el pesaje ya está en la base).</summary>
    public async Task NotifyWeighingSavedAsync(WeighingStage stage)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_settings.Enabled) return;

            var fault = _lastScale is { } scale ? FaultReason(scale) : "Sin lectura de la báscula";
            if (fault != null)
            {
                SetState(AccessFlowState.Fault, $"{fault}: la barrera no se abrió sola");
                await EnsureLightAsync(TrafficLightColor.Red);
                return;
            }

            var open = stage == WeighingStage.Entry ? _settings.OpenBarrierOnEntry : _settings.OpenBarrierOnExit;
            var stageText = stage == WeighingStage.Entry ? "Entrada" : "Salida";
            var text = $"{stageText} registrada: puede avanzar";

            if (open && _outputs.HasBarrier)
            {
                if (await _outputs.SetBarrierAsync(true))
                {
                    _barrierOpen = true;
                }
                else
                {
                    SetState(AccessFlowState.Fault, $"{stageText} registrada, pero la barrera no respondió");
                    await EnsureLightAsync(TrafficLightColor.Red);
                    return;
                }
            }

            _emptySince = null;
            SetState(AccessFlowState.Released, text);
            await EnsureLightAsync(TrafficLightColor.Green);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>El operador movió la barrera con los botones.</summary>
    public async Task NotifyManualBarrierAsync(bool open)
    {
        await _gate.WaitAsync();
        try
        {
            _barrierOpen = open;
            if (!_settings.Enabled || State == AccessFlowState.Fault) return;

            _emptySince = null;
            if (open)
                SetState(AccessFlowState.Released, "Barrera abierta por el operador");
            else if (_lastScale is { } s && s.WeightKg >= _settings.VehicleThresholdKg)
                SetState(AccessFlowState.Occupied, "Vehículo en la báscula");
            else
                SetState(AccessFlowState.Idle, IdleText);

            await EnsureLightAsync(DesiredLight());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// El equipo pudo cambiar sus salidas por su cuenta (reconexión, reinicio, vigilante):
    /// en la próxima <see cref="UpdateAsync"/> se vuelve a mandar el color que corresponde.
    /// </summary>
    public void InvalidateOutputs() => _appliedLight = null;

    /// <summary>
    /// Al cerrar la app o desconectar el equipo: semáforo en rojo y, solo si la báscula está vacía, barrera cerrada.
    /// </summary>
    public async Task EnterSafeStateAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (!_settings.Enabled) return;

            await _outputs.SetLightAsync(TrafficLightColor.Red);
            _appliedLight = TrafficLightColor.Red;

            var emptyScale = _lastScale is { Connected: true } s && s.WeightKg < _settings.VehicleThresholdKg;
            if (_barrierOpen && emptyScale && _outputs.HasBarrier && await _outputs.SetBarrierAsync(false))
                _barrierOpen = false;

            SetState(AccessFlowState.Fault, "Equipo en estado seguro");
        }
        finally
        {
            _gate.Release();
        }
    }

    // ── Internos ──────────────────────────────────────────

    private string IdleText => _settings.IdleLightGreen ? "Báscula libre: puede subir" : "Báscula libre";

    private string? FaultReason(ScaleSnapshot scale)
    {
        if (!_outputs.IsHealthy) return "Equipo de acceso desconectado o sin respuesta";
        if (!scale.Connected) return "Báscula desconectada";
        return null;
    }

    private TrafficLightColor DesiredLight() => State switch
    {
        AccessFlowState.Idle => _settings.IdleLightGreen ? TrafficLightColor.Green : TrafficLightColor.Red,
        AccessFlowState.Released => TrafficLightColor.Green,
        _ => TrafficLightColor.Red
    };

    private async Task GoIdleAsync()
    {
        if (_barrierOpen && _outputs.HasBarrier)
        {
            if (await _outputs.SetBarrierAsync(false))
            {
                _barrierOpen = false;
            }
            else
            {
                SetState(AccessFlowState.Fault, "La barrera no respondió al cerrar");
                return;
            }
        }
        else
        {
            _barrierOpen = false;
        }

        SetState(AccessFlowState.Idle, IdleText);
    }

    /// <summary>Manda el color solo si cambió o si la orden anterior falló (así se reintenta en la siguiente vuelta).</summary>
    private async Task EnsureLightAsync(TrafficLightColor color)
    {
        if (!_outputs.HasTrafficLight || _appliedLight == color) return;
        _appliedLight = await _outputs.SetLightAsync(color) ? color : null;
    }

    private void SetState(AccessFlowState state, string text)
    {
        if (State == state && StatusText == text) return;
        State = state;
        StatusText = text;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
