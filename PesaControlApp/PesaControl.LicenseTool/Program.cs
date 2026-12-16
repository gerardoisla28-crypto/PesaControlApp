using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using PesaControl.Core.Licensing;

// Herramienta del fabricante para las claves de activación de los módulos de pago (SAP y varios productos por pesaje).
//
//   keygen                       crea el par de claves (una sola vez) y escribe la pública en el código
//   emitir --modulo sap|productos --equipo XXXX-XXXX-XXXX-XXXX --cliente "Nombre" [--vence 2027-12-31]
//   verificar <clave>            muestra para quién y qué es una clave
//
// La clave privada vive en la carpeta de licencias (por defecto %USERPROFILE%\PesaControl-Licencias, o --dir).
// Nunca se sube a GitHub ni se copia al equipo del cliente: quien la tenga puede activar cualquier equipo.

var command = args.FirstOrDefault()?.ToLowerInvariant();
var options = ParseOptions(args.Skip(1).ToArray());
var dir = options.TryGetValue("dir", out var d) ? d
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "PesaControl-Licencias");
var privatePath = Path.Combine(dir, "clave-privada.pem");

try
{
    return command switch
    {
        "keygen" => KeyGen(),
        "emitir" => Issue(),
        "verificar" => Verify(),
        _ => Usage()
    };
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or FormatException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}

int Usage()
{
    Console.WriteLine("""
        Uso:
          keygen [--dir carpeta]
          emitir --modulo sap|productos --equipo XXXX-XXXX-XXXX-XXXX --cliente "Nombre" [--vence AAAA-MM-DD] [--dir carpeta]
          verificar <clave> [--dir carpeta]
        """);
    return 2;
}

int KeyGen()
{
    if (File.Exists(privatePath))
    {
        Console.Error.WriteLine($"Ya existe {privatePath}. No se reemplaza: las claves emitidas dejarían de valer.");
        return 1;
    }

    Directory.CreateDirectory(dir);
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    File.WriteAllText(privatePath, key.ExportPkcs8PrivateKeyPem());
    var spki = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    File.WriteAllText(Path.Combine(dir, "clave-publica.txt"), spki + Environment.NewLine);

    Console.WriteLine($"Clave privada: {privatePath}  (respáldela en un lugar seguro; si se pierde, hay que reemitir todas las claves)");
    Console.WriteLine($"Clave pública: {spki}");

    var source = FindPublicKeySource();
    if (source is null)
    {
        Console.WriteLine("No se encontró PesaControl.core/Licensing/LicensePublicKey.cs: copie la clave pública ahí a mano.");
        return 0;
    }

    var text = File.ReadAllText(source);
    var updated = Regex.Replace(text, "public const string Spki = \"[^\"]*\";", $"public const string Spki = \"{spki}\";");
    File.WriteAllText(source, updated);
    Console.WriteLine($"Clave pública escrita en {source}. Compile y suba ese cambio; la privada no.");
    return 0;
}

int Issue()
{
    var module = Required("modulo").ToLowerInvariant();
    if (!PaidModules.All.Contains(module))
        throw new ArgumentException($"Módulo desconocido \"{module}\". Use uno de: {string.Join(", ", PaidModules.All)}.");
    var machine = MachineIdentity.Normalize(Required("equipo"));
    var customer = Required("cliente").Trim();
    if (!Regex.IsMatch(machine, "^[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}$"))
        throw new ArgumentException("El código de equipo debe tener 16 caracteres (lo muestra la pestaña del módulo en Configuración, en el equipo del cliente).");
    DateOnly? expires = options.TryGetValue("vence", out var v)
        ? DateOnly.ParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture)
        : null;

    using var key = LoadPrivateKey();
    var license = new ModuleLicense
    {
        Module = module,
        MachineCode = machine,
        Customer = customer,
        IssuedOn = DateOnly.FromDateTime(DateTime.Today),
        ExpiresOn = expires
    };
    var code = LicenseVerifier.Sign(license, key);

    // Registro de lo emitido, para soporte y renovaciones.
    var log = Path.Combine(dir, "emitidas.csv");
    if (!File.Exists(log)) File.WriteAllText(log, "fecha;modulo;equipo;cliente;vence;clave" + Environment.NewLine);
    File.AppendAllText(log, $"{license.IssuedOn:yyyy-MM-dd};{module};{machine};{customer.Replace(';', ',')};{expires:yyyy-MM-dd};{code}{Environment.NewLine}");

    Console.WriteLine($"Clave para {PaidModules.DisplayName(module)} · {customer} · equipo {machine}" +
                      (expires is null ? " · sin vencimiento" : $" · vence {expires:dd-MM-yyyy}"));
    Console.WriteLine();
    Console.WriteLine(code);
    return 0;
}

int Verify()
{
    var code = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
               ?? throw new ArgumentException("Falta la clave.");
    using var key = LoadPrivateKey();
    var verifier = new LicenseVerifier(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    var license = verifier.Read(code);
    if (license is null)
    {
        Console.WriteLine("La clave no es válida o no fue firmada con esta clave privada.");
        return 1;
    }
    Console.WriteLine($"Módulo: {license.Module}\nEquipo: {license.MachineCode}\nCliente: {license.Customer}\n" +
                      $"Emitida: {license.IssuedOn:dd-MM-yyyy}\nVence: {(license.ExpiresOn is { } e ? e.ToString("dd-MM-yyyy") : "no vence")}");
    return 0;
}

ECDsa LoadPrivateKey()
{
    if (!File.Exists(privatePath))
        throw new IOException($"No existe {privatePath}. Ejecute primero: keygen");
    var key = ECDsa.Create();
    key.ImportFromPem(File.ReadAllText(privatePath));
    return key;
}

string Required(string name)
    => options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new ArgumentException($"Falta --{name}.");

static Dictionary<string, string> ParseOptions(string[] items)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < items.Length; i++)
    {
        if (!items[i].StartsWith("--", StringComparison.Ordinal)) continue;
        var name = items[i][2..];
        result[name] = i + 1 < items.Length && !items[i + 1].StartsWith("--", StringComparison.Ordinal) ? items[++i] : "";
    }
    return result;
}

static string? FindPublicKeySource()
{
    for (var folder = new DirectoryInfo(Directory.GetCurrentDirectory()); folder is not null; folder = folder.Parent)
    {
        foreach (var candidate in new[]
                 {
                     Path.Combine(folder.FullName, "PesaControl.core", "Licensing", "LicensePublicKey.cs"),
                     Path.Combine(folder.FullName, "PesaControlApp", "PesaControl.core", "Licensing", "LicensePublicKey.cs")
                 })
        {
            if (File.Exists(candidate)) return candidate;
        }
    }
    return null;
}
