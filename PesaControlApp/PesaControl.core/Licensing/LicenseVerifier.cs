using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PesaControl.Core.Licensing;

/// <summary>
/// Comprueba las claves de activación de los módulos de pago sin conexión: firma del fabricante, módulo,
/// equipo y vencimiento. Solo contiene la clave pública; las claves se generan con <c>PesaControl.LicenseTool</c>,
/// que usa la clave privada guardada fuera del repositorio.
/// </summary>
public sealed class LicenseVerifier
{
    public const string Prefix = "PC1.";

    private readonly byte[] _publicKey;

    /// <param name="publicKeySpki">Clave pública en formato SubjectPublicKeyInfo, en base64.</param>
    public LicenseVerifier(string publicKeySpki) => _publicKey = Convert.FromBase64String(publicKeySpki);

    /// <summary>Verificador con la clave pública del fabricante incluida en la aplicación.</summary>
    public static LicenseVerifier Default { get; } = new(LicensePublicKey.Spki);

    public LicenseCheck Check(string? activationKey, string module, string machineCode, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(activationKey)) return new(LicenseState.Missing, null);

        var license = Read(activationKey);
        if (license is null) return new(LicenseState.Invalid, null);
        if (!string.Equals(license.Module, module, StringComparison.OrdinalIgnoreCase))
            return new(LicenseState.OtherModule, license);
        if (MachineIdentity.Normalize(license.MachineCode) != MachineIdentity.Normalize(machineCode))
            return new(LicenseState.OtherMachine, license);
        if (license.ExpiresOn is { } until && today > until)
            return new(LicenseState.Expired, license);
        return new(LicenseState.Valid, license);
    }

    /// <summary>Lee la clave si la firma es del fabricante; null si está mal formada o alterada.</summary>
    public ModuleLicense? Read(string activationKey)
    {
        // Al copiar desde un correo suelen colarse espacios o saltos de línea.
        var key = new string(activationKey.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (!key.StartsWith(Prefix, StringComparison.Ordinal)) return null;

        var parts = key[Prefix.Length..].Split('.');
        if (parts.Length != 2) return null;

        try
        {
            var payload = FromBase64Url(parts[0]);
            var signature = FromBase64Url(parts[1]);

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(_publicKey, out _);
            if (!ecdsa.VerifyData(payload, signature, HashAlgorithmName.SHA256)) return null;

            return JsonSerializer.Deserialize<ModuleLicense>(payload);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Firma una licencia (lo usa la herramienta del fabricante y las pruebas; la aplicación nunca firma).</summary>
    public static string Sign(ModuleLicense license, ECDsa privateKey)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(license);
        var signature = privateKey.SignData(payload, HashAlgorithmName.SHA256);
        return Prefix + ToBase64Url(payload) + "." + ToBase64Url(signature);
    }

    private static string ToBase64Url(byte[] data)
        => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
