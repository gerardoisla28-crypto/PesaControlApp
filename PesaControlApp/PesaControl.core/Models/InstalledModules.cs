namespace PesaControl.Core.Models;

/// <summary>
/// Módulos adicionales instalados en este puesto. Se eligen al instalar (primer arranque) y el SuperAdmin
/// puede cambiarlos en Configuración › Puesto. Un módulo apagado desaparece de la interfaz por completo.
/// </summary>
public record InstalledModules(bool Camera, bool Barrier, bool TrafficLight)
{
    /// <summary>Hay equipo de control de acceso (barrera, semáforo o ambos).</summary>
    public bool AccessControl => Barrier || TrafficLight;

    public static InstalledModules All => new(true, true, true);
}
