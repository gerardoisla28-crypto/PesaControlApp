namespace PesaControl.Core.Models;

/// <summary>
/// Marca visible del producto: nombre, empresa desarrolladora y versión.
/// Cambiar la marca se hace aquí; el icono se genera con PesaControl/Assets/generar_icono.py (y la versión en el &lt;Version&gt; de PesaControl.UI.csproj).
/// Los nombres internos (espacios de nombres, carpeta %LocalAppData%\PesaControl, base de datos,
/// extensión .pesabackup) no se tocan para que las instalaciones y respaldos existentes sigan sirviendo.
/// </summary>
public static class AppBrand
{
    public const string Name = "WeighTruck";
    public const string NameUpper = "WEIGHTRUCK";
    public const string Developer = "PM7 Group";
    public const string Tagline = "Sistema de pesaje de camiones";
    public const string Version = "2.0.0";

    public static string DevelopedBy => $"Desarrollado por {Developer}";
    public static string VersionLabel => $"v{Version}";
    public static string LoginTitle => $"{Name} - Iniciar sesión";
    public static string DashboardTitle => $"{Name} - Panel";
    public static string LoginFooter => $"{DevelopedBy}  ·  {VersionLabel}";
}
