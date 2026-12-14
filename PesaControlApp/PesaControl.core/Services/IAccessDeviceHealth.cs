namespace PesaControl.Core.Services;

/// <summary>
/// Salud de un equipo de control de acceso: si sigue respondiendo después de conectado.
/// Lo usa la automatización del pesaje para pasar a estado seguro (semáforo en rojo) cuando el equipo deja de responder.
/// </summary>
public interface IAccessDeviceHealth
{
    /// <summary>Conectado y respondiendo a la última consulta u orden.</summary>
    bool IsHealthy { get; }

    /// <summary>Cambio de <see cref="IsHealthy"/>. Puede llegar desde cualquier hilo.</summary>
    event EventHandler<bool>? HealthChanged;

    /// <summary>
    /// El equipo cambió sus salidas por su cuenta (p. ej. su vigilante puso el semáforo en rojo):
    /// hay que volver a mandarle el estado que corresponde.
    /// </summary>
    event EventHandler? OutputsReset;

    /// <summary>
    /// Activa o desactiva el pulso de vida (consulta periódica). En los equipos que lo admiten también arma el
    /// vigilante del propio equipo, que pone el semáforo en rojo si la app deja de comunicarse.
    /// </summary>
    void SetHeartbeat(bool enabled);
}
