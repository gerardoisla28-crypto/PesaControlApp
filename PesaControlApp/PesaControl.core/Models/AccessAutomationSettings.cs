namespace PesaControl.Core.Models;

/// <summary>
/// Cómo se mueven solos la barrera y el semáforo durante el pesaje. Es configuración de cada puesto:
/// vive en el almacén local (tabla SystemConfigs), no en la base compartida.
/// </summary>
public class AccessAutomationSettings
{
    /// <summary>Apagado: la barrera y el semáforo solo se mueven con los botones (como antes).</summary>
    public bool Enabled { get; set; }

    /// <summary>Abrir la barrera al guardar la pesada de entrada.</summary>
    public bool OpenBarrierOnEntry { get; set; } = true;

    /// <summary>Abrir la barrera al guardar la pesada de salida.</summary>
    public bool OpenBarrierOnExit { get; set; } = true;

    /// <summary>Desde este peso se considera que hay un vehículo sobre la báscula.</summary>
    public decimal VehicleThresholdKg { get; set; } = 500;

    /// <summary>
    /// Segundos que la báscula debe seguir vacía antes de cerrar la barrera. La barrera nunca se cierra
    /// sola mientras haya peso sobre la báscula.
    /// </summary>
    public int CloseDelaySeconds { get; set; } = 5;

    /// <summary>Color con la báscula libre: verde (puede subir) o rojo (espere la indicación del operador).</summary>
    public bool IdleLightGreen { get; set; } = true;

    /// <summary>Conectar el equipo de acceso al abrir la app.</summary>
    public bool AutoConnect { get; set; } = true;

    /// <summary>Equipo (nombre en Control) que se conecta al abrir la app. Vacío = el primero de la lista.</summary>
    public string DeviceName { get; set; } = "";

    /// <summary>
    /// Pulso de vida con el equipo: si la app deja de responder, el equipo pone el semáforo en rojo por su cuenta
    /// (Arduino con el sketch nuevo). En Modbus se usa para detectar que el módulo dejó de responder.
    /// </summary>
    public bool Heartbeat { get; set; } = true;

    public const decimal MinThresholdKg = 50;
    public const int MaxCloseDelaySeconds = 120;

    /// <summary>Lleva los valores a rangos seguros (un umbral 0 dejaría la barrera sin poder cerrarse nunca).</summary>
    public AccessAutomationSettings Normalized()
    {
        var copy = (AccessAutomationSettings)MemberwiseClone();
        if (copy.VehicleThresholdKg < MinThresholdKg) copy.VehicleThresholdKg = MinThresholdKg;
        copy.CloseDelaySeconds = Math.Clamp(copy.CloseDelaySeconds, 0, MaxCloseDelaySeconds);
        return copy;
    }
}
