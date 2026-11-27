using PesaControl.Core.Models;

namespace PesaControl.Data.Data;

/// <summary>
/// Dónde y cómo se guardan las fotos de los pesajes. La base guarda rutas relativas a la carpeta raíz
/// (por ejemplo <c>2026/11/STGO-000123-entry-cam.jpg</c>), de modo que otro puesto que use la misma
/// carpeta compartida encuentra las mismas fotos. Las rutas absolutas antiguas se siguen leyendo tal cual.
/// </summary>
public static class PhotoStorage
{
    public const string RootSettingKey = "photos_root";
    public const string DvrChannelsSettingKey = "photos_dvr_channels";

    /// <summary>Canales del DVR que se fotografían en cada pesaje (los elige el administrador).</summary>
    public static IReadOnlyList<int> DvrChannels { get; private set; } = [1, 2, 3, 4];

    public static string Root => DatabaseSettings.GetPhotosDirectory();

    public static async Task LoadSettingsAsync(DatabaseService db)
    {
        var root = await db.GetSettingAsync(RootSettingKey);
        DatabaseSettings.ConfiguredPhotosDirectory = string.IsNullOrWhiteSpace(root) ? null : root.Trim();

        var channels = await db.GetSettingAsync(DvrChannelsSettingKey);
        if (channels is not null) DvrChannels = ParseChannels(channels);
    }

    public static async Task SaveSettingsAsync(DatabaseService db, string? root, IEnumerable<int> dvrChannels)
    {
        root = string.IsNullOrWhiteSpace(root) ? null : root.Trim();
        if (root is not null && !Path.IsPathFullyQualified(root))
            throw new ArgumentException("Indique una carpeta completa, por ejemplo D:\\Fotos o \\\\SERVIDOR\\Fotos.");

        var channels = dvrChannels.Distinct().Order().ToList();
        await db.SetSettingAsync(RootSettingKey, root);
        // Una lista vacía se guarda como "0" para distinguirla de "sin configurar" (que fotografía todos).
        await db.SetSettingAsync(DvrChannelsSettingKey, channels.Count == 0 ? "0" : string.Join(',', channels));

        DatabaseSettings.ConfiguredPhotosDirectory = root;
        DvrChannels = channels;
    }

    private static List<int> ParseChannels(string value)
        => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => int.TryParse(v, out var n) ? n : 0)
            .Where(n => n > 0)
            .Distinct().Order().ToList();

    /// <summary>Ruta relativa nueva, organizada por año y mes: <c>yyyy/MM/{ticket}-{etiqueta}.jpg</c>.</summary>
    public static string BuildRelativePath(DateTime when, string ticketNumber, string label)
        => $"{when:yyyy}/{when:MM}/{SafeFileName(ticketNumber)}-{SafeFileName(label)}.jpg";

    /// <summary>Carpeta relativa del mes de un pesaje, para ubicar fotos que llegan de otro puesto.</summary>
    public static string MonthFolder(DateTime when) => $"{when:yyyy}/{when:MM}";

    /// <summary>Ruta completa de una ruta guardada: las relativas cuelgan de la raíz; las absolutas antiguas se respetan.</summary>
    public static string Resolve(string storedPath)
    {
        if (Path.IsPathFullyQualified(storedPath)) return storedPath;
        var parts = storedPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return Path.Combine(new[] { Root }.Concat(parts).ToArray());
    }

    /// <summary>Rutas completas de las fotos de una etapa que existen en disco.</summary>
    public static IReadOnlyList<string> ExistingFiles(string? stored)
        => PhotoList.Split(stored).Select(Resolve).Where(File.Exists).ToList();

    public static bool HasAny(string? stored) => ExistingFiles(stored).Count > 0;

    /// <summary>Guarda la imagen: primero en un temporal y luego se renombra, para no dejar archivos a medias.</summary>
    public static async Task SaveAsync(string relativePath, byte[] jpeg, CancellationToken ct = default)
    {
        var fullPath = Resolve(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temp = fullPath + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, jpeg, ct);
            File.Move(temp, fullPath, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>
    /// Valida una ruta relativa que viene de afuera (un respaldo): sin raíz, sin "..", con nombres válidos.
    /// Devuelve la ruta normalizada con "/" o null si no es segura.
    /// </summary>
    public static string? NormalizeRelative(string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate) || Path.IsPathRooted(candidate)) return null;
        var parts = candidate.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        foreach (var part in parts)
        {
            if (part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':'))
                return null;
        }
        return string.Join('/', parts);
    }

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Trim().Select(c => invalid.Contains(c) || c == PhotoList.Separator ? '_' : c).ToArray();
        return chars.Length == 0 ? "sin-ticket" : new string(chars);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { /* el temporal queda; se sobrescribe en el próximo intento */ }
        catch (UnauthorizedAccessException) { /* ídem */ }
    }
}
