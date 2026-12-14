using System.IO.Compression;
using System.Text;
using PesaControl.Core.Models;
using PesaControl.Data.Data;
using PesaControl.Data.Services;

namespace PesaControl.Tests;

/// <summary>Restaurar un respaldo comprueba su suma de control antes de borrar nada.</summary>
public class BackupRestoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pesacontrol-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseService _db;
    private readonly ExportImportService _service;

    public BackupRestoreTests()
    {
        _db = new DatabaseService(Path.Combine(_dir, "test.db"));
        _service = new ExportImportService(_db);
    }

    private async Task<string> ExportWithOneCompanyAsync()
    {
        await _db.InitializeAsync();
        await using (var ctx = _db.CreateContext())
        {
            ctx.Companies.Add(new Company { Name = "Áridos del Sur" });
            await ctx.SaveChangesAsync();
        }
        var path = Path.Combine(_dir, "respaldo.pesabackup");
        await _service.ExportAsync(path);
        return path;
    }

    [Fact]
    public async Task Untouched_backup_restores()
    {
        var path = await ExportWithOneCompanyAsync();

        var result = await _service.ImportAsync(path);

        Assert.True(result.Success, result.Message);
        Assert.Equal(1, result.CompaniesImported);
    }

    [Fact]
    public async Task Older_backup_without_checksum_file_uses_embedded_checksum()
    {
        var path = await ExportWithOneCompanyAsync();
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
            archive.GetEntry("export.sha256")!.Delete();

        var result = await _service.ImportAsync(path);

        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public async Task Modified_backup_is_rejected_and_data_is_kept()
    {
        var path = await ExportWithOneCompanyAsync();
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry("export.json")!;
            string json;
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8)) json = reader.ReadToEnd();
            entry.Delete();
            var tampered = archive.CreateEntry("export.json");
            using var writer = new StreamWriter(tampered.Open(), Encoding.UTF8);
            Assert.Contains("del Sur", json);
            writer.Write(json.Replace("del Sur", "del Norte"));
        }

        var result = await _service.ImportAsync(path);

        Assert.False(result.Success);
        Assert.Contains("suma de control", result.Message);
        await using var ctx = _db.CreateContext();
        Assert.Equal("Áridos del Sur", Assert.Single(ctx.Companies).Name);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
