using System.Security.Cryptography;
using System.Text;

namespace PesaControl.Core.Licensing;

/// <summary>
/// Código de equipo para las activaciones de pago: huella corta del identificador de Windows
/// (<c>HKLM\SOFTWARE\Microsoft\Cryptography\MachineGuid</c>). No cambia al reinstalar PesaControl,
/// pero sí al reinstalar Windows: en ese caso hay que pedir una clave nueva.
/// </summary>
public static class MachineIdentity
{
    private static string? _cached;

    /// <summary>Código de 16 caracteres en grupos de 4 (p. ej. <c>7F3A-91C2-0B5D-E8A4</c>), el que el cliente envía para activar.</summary>
    public static string Current => _cached ??= FromRawId(ReadRawId());

    /// <summary>Convierte un identificador bruto en el código de equipo (público para las pruebas y la herramienta de claves).</summary>
    public static string FromRawId(string rawId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("PesaControl.Machine.v1|" + rawId.Trim().ToUpperInvariant()));
        var hex = Convert.ToHexString(hash, 0, 8);
        return $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}";
    }

    /// <summary>Normaliza lo que escribe una persona (minúsculas, sin guiones o con espacios) al formato del código.</summary>
    public static string Normalize(string? code)
    {
        var hex = new string((code ?? "").Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        return hex.Length == 16 ? $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}" : hex;
    }

    private static string ReadRawId()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string guid && !string.IsNullOrWhiteSpace(guid))
                return guid;
        }

        // Linux (compilación y pruebas en la nube).
        foreach (var path in new[] { "/etc/machine-id", "/var/lib/dbus/machine-id" })
        {
            try
            {
                if (File.Exists(path)) return File.ReadAllText(path).Trim();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return Environment.MachineName;
    }
}
