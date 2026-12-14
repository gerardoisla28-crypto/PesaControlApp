using System.Security.Cryptography;
using System.Text;
using PesaControl.Core.Services;

namespace PesaControl.Data.Security;

/// <summary>
/// Cifra con DPAPI (ámbito del equipo) los secretos que se guardan en la base, como la contraseña del DVR.
/// El valor guardado lleva el prefijo <c>dpapi:</c>; un valor sin prefijo es de una base anterior y se lee tal cual,
/// y quedará cifrado la próxima vez que se guarde.
/// </summary>
/// <remarks>
/// DPAPI solo descifra en el mismo equipo: si la base se lleva a otro PC (por ejemplo, al restaurar un respaldo),
/// la contraseña se lee vacía y hay que volver a escribirla en Configuración › Cámaras.
/// </remarks>
public static class SecretProtector
{
    public const string Prefix = "dpapi:";

    // Entropía fija de la aplicación: evita que otro programa del mismo equipo descifre el valor con una llamada genérica.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PesaControl.SecretProtector.v1");

    public static string Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain) || plain.StartsWith(Prefix, StringComparison.Ordinal))
            return plain ?? "";

        // DPAPI solo existe en Windows; en Linux (compilación y pruebas en la nube) se guarda sin cifrar.
        if (!OperatingSystem.IsWindows())
            return plain;

        var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.LocalMachine);
        return Prefix + Convert.ToBase64String(cipher);
    }

    public static string Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored) || !stored.StartsWith(Prefix, StringComparison.Ordinal))
            return stored ?? "";

        if (!OperatingSystem.IsWindows())
        {
            AppLog.Warning("Seguridad", "Hay una contraseña cifrada con DPAPI y este sistema no puede descifrarla.");
            return "";
        }

        try
        {
            var cipher = Convert.FromBase64String(stored[Prefix.Length..]);
            var plain = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            AppLog.Error("Seguridad", "No se pudo descifrar una contraseña guardada (¿base copiada desde otro equipo?). Vuelva a escribirla.", ex);
            return "";
        }
    }
}
