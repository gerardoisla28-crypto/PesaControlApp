using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PesaControl.Core.Models;
using PesaControl.Data.Data;
using PesaControl.Core.Security;

namespace PesaControl.Data.Services;

public class ExportImportService
{
    private readonly DatabaseService _db;
    private readonly IPasswordHasher _passwordHasher = new Argon2idPasswordHasher();

    // Preferencias propias de cada equipo: no viajan en el respaldo ni se pisan al restaurar.
    private static readonly string[] StationOnlyKeys = [DatabaseService.StationCodeKey, PhotoStorage.RootSettingKey];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public ExportImportService(DatabaseService db)
    {
        _db = db;
    }

    public async Task ExportAsync(string destinationPath, IProgress<int>? progress = null)
    {
        var package = await GatherDataAsync(progress);
        var json = JsonSerializer.Serialize(package, JsonOptions);

        await using var zipStream = new FileStream(destinationPath, FileMode.Create);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create);

        var jsonEntry = archive.CreateEntry("export.json", CompressionLevel.Optimal);
        await using (var jsonStream = jsonEntry.Open())
        await using (var writer = new StreamWriter(jsonStream, Encoding.UTF8))
        {
            await writer.WriteAsync(json);
        }

        // Suma de control del export.json tal como se escribió: al restaurar se comprueba antes de tocar la base.
        var checksumEntry = archive.CreateEntry(ChecksumEntryName, CompressionLevel.Optimal);
        await using (var checksumStream = checksumEntry.Open())
        await using (var checksumWriter = new StreamWriter(checksumStream, new UTF8Encoding(false)))
        {
            await checksumWriter.WriteAsync(ComputeSha256(json));
        }

        int photoIndex = 0;
        int totalPhotos = package.Photos.Count;
        foreach (var photo in package.Photos)
        {
            if (File.Exists(photo.SourcePath))
            {
                var photoEntry = archive.CreateEntry(photo.RelativePath, CompressionLevel.Optimal);
                await using var entryStream = photoEntry.Open();
                await using var fileStream = File.OpenRead(photo.SourcePath);
                await fileStream.CopyToAsync(entryStream);
            }
            photoIndex++;
            progress?.Report(50 + (photoIndex * 40 / Math.Max(totalPhotos, 1)));
        }

        var metadata = new
        {
            exportedAt = package.ExportedAt,
            appVersion = package.AppVersion,
            schemaVersion = package.SchemaVersion,
            totalRecords = new
            {
                companies = package.Companies.Count,
                products = package.Products.Count,
                drivers = package.Drivers.Count,
                operators = package.Operators.Count,
                users = package.Users.Count,
                weighings = package.WeighingRecords.Count,
                configs = package.SystemConfigs.Count,
                photos = package.Photos.Count
            }
        };

        var metaJson = JsonSerializer.Serialize(metadata, JsonOptions);
        var metaEntry = archive.CreateEntry("metadata.json", CompressionLevel.Optimal);
        await using (var metaStream = metaEntry.Open())
        await using (var metaWriter = new StreamWriter(metaStream, Encoding.UTF8))
        {
            await metaWriter.WriteAsync(metaJson);
        }

        progress?.Report(100);
    }

    public async Task<ImportResult> ImportAsync(string sourcePath, IProgress<int>? progress = null)
    {
        var result = new ImportResult();

        try
        {
            progress?.Report(0);

            ExportPackage? package;
            Dictionary<string, byte[]> extractedPhotos = [];

            await using (var zipStream = File.OpenRead(sourcePath))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read))
            {
                var jsonEntry = archive.GetEntry("export.json")
                    ?? throw new InvalidDataException("export.json no encontrado en el archivo de respaldo");
                if (jsonEntry.Length > MaxBackupJsonBytes)
                    throw new InvalidDataException("El archivo de respaldo es demasiado grande.");

                string json;
                await using (var jsonStream = jsonEntry.Open())
                using (var reader = new StreamReader(jsonStream, Encoding.UTF8))
                {
                    json = await reader.ReadToEndAsync();
                }

                package = JsonSerializer.Deserialize<ExportPackage>(json, JsonOptions);
                if (package == null)
                    throw new InvalidDataException("El archivo de respaldo contiene datos inválidos");

                // Antes de borrar nada se comprueba que el respaldo no esté dañado ni modificado.
                if (!await HasValidChecksumAsync(archive, json, package))
                    throw new InvalidDataException("El respaldo está dañado o fue modificado (la suma de control no coincide). No se restauró nada.");

                foreach (var entry in archive.Entries)
                {
                    if (entry.FullName.StartsWith("photos/") && !entry.FullName.EndsWith("/"))
                    {
                        // La ruta dentro del zip se valida: un respaldo alterado no puede escribir fuera de la carpeta de fotos.
                        var relative = PhotoStorage.NormalizeRelative(entry.FullName["photos/".Length..]);
                        if (relative is null || entry.Length > MaxBackupPhotoBytes) continue;
                        await using var entryStream = entry.Open();
                        using var ms = new MemoryStream();
                        await entryStream.CopyToAsync(ms);
                        extractedPhotos[relative] = ms.ToArray();
                    }
                }
            }

            progress?.Report(10);

            progress?.Report(20);

            using var context = _db.CreateContext();
            await context.Database.MigrateAsync();

            // El código de puesto y la carpeta de fotos son de este equipo: se conservan aunque el respaldo venga de otro puesto.
            var stationCode = await _db.GetStationCodeAsync();
            var photosRoot = await _db.GetSettingAsync(PhotoStorage.RootSettingKey);

            // La restauración reemplaza todos los datos; si algo falla, la transacción deja la base como estaba.
            await using var transaction = await context.Database.BeginTransactionAsync();
            await ClearAllTablesAsync(context);

            foreach (var entity in context.ChangeTracker.Entries().ToList())
            {
                entity.State = EntityState.Detached;
            }

            progress?.Report(30);

            if (package.Companies.Count > 0)
            {
                context.Companies.AddRange(package.Companies);
                await context.SaveChangesAsync();
            }
            result.CompaniesImported = package.Companies.Count;

            if (package.Products.Count > 0)
            {
                context.Products.AddRange(package.Products);
                await context.SaveChangesAsync();
            }
            result.ProductsImported = package.Products.Count;

            if (package.Drivers.Count > 0)
            {
                context.Drivers.AddRange(package.Drivers);
                await context.SaveChangesAsync();
            }
            result.DriversImported = package.Drivers.Count;

            if (package.Operators.Count > 0)
            {
                context.Operators.AddRange(package.Operators);
                await context.SaveChangesAsync();
            }
            result.OperatorsImported = package.Operators.Count;

            if (package.Users.Count > 0)
            {
                foreach (var user in package.Users)
                {
                    if (string.IsNullOrWhiteSpace(user.PasswordHash) && !string.IsNullOrWhiteSpace(user.LegacyPassword))
                        user.PasswordHash = _passwordHasher.Hash(user.LegacyPassword);
                    user.LegacyPassword = null;
                    if (string.IsNullOrWhiteSpace(user.PasswordHash))
                        throw new InvalidDataException($"El usuario '{user.Username}' no contiene una contraseña válida.");
                }
                context.Users.AddRange(package.Users);
                await context.SaveChangesAsync();
            }
            result.UsersImported = package.Users.Count;

            if (package.CameraConfigs.Count > 0)
            {
                context.CameraConfigs.AddRange(package.CameraConfigs);
                await context.SaveChangesAsync();
            }
            result.CameraConfigsImported = package.CameraConfigs.Count;

            if (package.BarrierConfigs.Count > 0)
            {
                context.BarrierConfigs.AddRange(package.BarrierConfigs);
                await context.SaveChangesAsync();
            }
            result.BarrierConfigsImported = package.BarrierConfigs.Count;

            if (package.TrafficLightConfigs.Count > 0)
            {
                context.TrafficLightConfigs.AddRange(package.TrafficLightConfigs);
                await context.SaveChangesAsync();
            }
            result.TrafficLightConfigsImported = package.TrafficLightConfigs.Count;

            if (package.TicketTemplates.Count > 0)
            {
                context.TicketTemplates.AddRange(package.TicketTemplates);
                await context.SaveChangesAsync();
            }
            result.TicketTemplatesImported = package.TicketTemplates.Count;

            if (package.WeighingRecords.Count > 0)
            {
                context.WeighingRecords.AddRange(package.WeighingRecords);
                await context.SaveChangesAsync();
            }
            result.WeighingRecordsImported = package.WeighingRecords.Count;

            if (package.SystemConfigs.Count > 0)
            {
                context.SystemConfigs.AddRange(package.SystemConfigs.Where(c => !StationOnlyKeys.Contains(c.Key)));
                await context.SaveChangesAsync();
            }
            result.SystemConfigsImported = package.SystemConfigs.Count;

            if (stationCode is not null)
            {
                context.SystemConfigs.Add(new SystemConfig { Key = DatabaseService.StationCodeKey, Value = stationCode });
                await context.SaveChangesAsync();
            }
            if (!string.IsNullOrWhiteSpace(photosRoot))
            {
                context.SystemConfigs.Add(new SystemConfig { Key = PhotoStorage.RootSettingKey, Value = photosRoot });
                await context.SaveChangesAsync();
            }

            progress?.Report(70);

            foreach (var kvp in extractedPhotos)
            {
                var destPath = PhotoStorage.Resolve(kvp.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                await File.WriteAllBytesAsync(destPath, kvp.Value);
            }
            result.PhotosImported = extractedPhotos.Count;

            progress?.Report(90);

            if (package.WeighingRecords.Count > 0)
            {
                foreach (var record in package.WeighingRecords)
                {
                    record.PhotoPath = RestoredPhotoPaths(record.PhotoPath, extractedPhotos);
                    record.PhotoPathExit = RestoredPhotoPaths(record.PhotoPathExit, extractedPhotos);
                }

                await context.SaveChangesAsync();
            }

            await transaction.CommitAsync();

            result.Success = true;
            result.Message = $"Importación completada. {result.WeighingRecordsImported} registros de pesaje, " +
                             $"{result.CompaniesImported} empresas, {result.ProductsImported} productos, " +
                             $"{result.DriversImported} conductores, {result.OperatorsImported} operadores, " +
                             $"{result.UsersImported} usuarios, {result.PhotosImported} fotos restaurados.";

            progress?.Report(100);
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"Error durante la importación: {ex.Message}";
        }

        return result;
    }

    private static IEnumerable<string> GetTableNames(AppDbContext context)
        => context.Model.GetEntityTypes().Select(t => t.GetTableName()).OfType<string>().Distinct();

    private static async Task ClearAllTablesAsync(AppDbContext context)
    {
        // Con las claves foráneas diferidas hasta el commit, el orden de borrado no importa.
        await context.Database.ExecuteSqlRawAsync("PRAGMA defer_foreign_keys = ON;");
        foreach (var table in GetTableNames(context))
        {
#pragma warning disable EF1002 // los nombres salen del modelo de EF, no de entrada del usuario
            await context.Database.ExecuteSqlRawAsync($"DELETE FROM \"{table}\"");
#pragma warning restore EF1002
        }
        // Reinicia los contadores de autoincremento; los registros importados traen su propio Id.
        await context.Database.ExecuteSqlRawAsync("DELETE FROM sqlite_sequence");
    }

    private async Task<ExportPackage> GatherDataAsync(IProgress<int>? progress = null)
    {
        progress?.Report(0);
        var package = new ExportPackage
        {
            SchemaVersion = 1,
            AppVersion = PesaControl.Core.Models.AppBrand.Version,
            ExportedAt = DateTime.UtcNow
        };

        using var context = _db.CreateContext();

        package.Companies = await context.Companies.ToListAsync();
        progress?.Report(5);

        package.Products = await context.Products.ToListAsync();
        progress?.Report(10);

        package.Drivers = await context.Drivers.ToListAsync();
        ClearNavProperties(package.Drivers, d => d.Company = null);
        progress?.Report(15);

        package.Operators = await context.Operators.ToListAsync();
        ClearNavProperties(package.Operators, o => o.Company = null);
        progress?.Report(20);

        package.Users = await context.Users.ToListAsync();
        progress?.Report(25);

        package.WeighingRecords = await context.WeighingRecords.ToListAsync();
        ClearNavProperties(package.WeighingRecords, w =>
        {
            w.Product = null;
            w.Company = null;
        });
        progress?.Report(35);

        progress?.Report(40);

        // El código de puesto es propio de cada equipo: no viaja en los respaldos.
        package.SystemConfigs = await context.SystemConfigs.Where(c => !StationOnlyKeys.Contains(c.Key)).ToListAsync();
        progress?.Report(45);

        package.BarrierConfigs = await context.BarrierConfigs.ToListAsync();
        package.TrafficLightConfigs = await context.TrafficLightConfigs.ToListAsync();
        package.CameraConfigs = await context.CameraConfigs.ToListAsync();
        package.TicketTemplates = await context.TicketTemplates.ToListAsync();
        progress?.Report(50);

        var photoFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var weigh in package.WeighingRecords)
        {
            foreach (var stored in PhotoList.Split(weigh.PhotoPath).Concat(PhotoList.Split(weigh.PhotoPathExit)))
            {
                var source = PhotoStorage.Resolve(stored);
                if (!File.Exists(source)) continue;
                // Las rutas relativas conservan su carpeta de año y mes; las absolutas antiguas van a la raíz.
                var name = Path.IsPathFullyQualified(stored) ? Path.GetFileName(stored) : PhotoStorage.NormalizeRelative(stored);
                if (name is null || !photoFiles.Add(name)) continue;
                package.Photos.Add(new PhotoEntry { FileName = name, RelativePath = $"photos/{name}", SourcePath = source });
            }
        }

        var json = JsonSerializer.Serialize(package, JsonOptions);
        package.Checksum = ComputeSha256(json);

        progress?.Report(55);

        return package;
    }

    private static void ClearNavProperties<T>(List<T> items, Action<T> clearAction)
    {
        foreach (var item in items)
        {
            clearAction(item);
        }
    }

    private const string ChecksumEntryName = "export.sha256";
    private const long MaxBackupJsonBytes = 500L * 1024 * 1024;
    private const long MaxBackupPhotoBytes = 50L * 1024 * 1024;

    /// <summary>
    /// Respaldos nuevos: export.sha256 guarda la suma del export.json exacto. Respaldos anteriores: la suma va dentro
    /// del paquete y se calculó con el campo Checksum vacío, así que se vuelve a serializar igual para compararla.
    /// </summary>
    private static async Task<bool> HasValidChecksumAsync(ZipArchive archive, string json, ExportPackage package)
    {
        var checksumEntry = archive.GetEntry(ChecksumEntryName);
        if (checksumEntry is not null)
        {
            if (checksumEntry.Length > 1024) return false;
            await using var stream = checksumEntry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var expected = (await reader.ReadToEndAsync()).Trim();
            return string.Equals(expected, ComputeSha256(json), StringComparison.OrdinalIgnoreCase);
        }

        var embedded = package.Checksum;
        if (string.IsNullOrWhiteSpace(embedded)) return false;
        package.Checksum = "";
        var recomputed = ComputeSha256(JsonSerializer.Serialize(package, JsonOptions));
        package.Checksum = embedded;
        return string.Equals(embedded, recomputed, StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeSha256(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    // Las rutas relativas se conservan. Una ruta absoluta antigua cuya foto viene en el respaldo pasa a ser
    // relativa (la foto se restauró en la raíz); si no viene, se deja tal cual por si el archivo sigue ahí.
    private static string? RestoredPhotoPaths(string? stored, Dictionary<string, byte[]> extractedPhotos)
        => PhotoList.Join(PhotoList.Split(stored).Select(path =>
            Path.IsPathFullyQualified(path) && extractedPhotos.ContainsKey(Path.GetFileName(path))
                ? Path.GetFileName(path)
                : path));
}
