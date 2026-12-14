using PesaControl.Core.Models;
using PesaControl.Data.Data;

namespace PesaControl.Tests;

/// <summary>Primer arranque con SuperAdmin y protección del último SuperAdmin activo.</summary>
public class SuperAdminTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pesacontrol-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseService _db;

    public SuperAdminTests()
    {
        _db = new DatabaseService(Path.Combine(_dir, "test.db"));
    }

    [Fact]
    public async Task First_run_requires_a_14_character_password()
    {
        await _db.InitializeAsync();
        Assert.False(await _db.HasSuperAdminAsync());

        await Assert.ThrowsAsync<ArgumentException>(() => _db.ProvisionSuperAdminAsync("soporte", "corta12345678", "Ana Pérez"));
        await _db.ProvisionSuperAdminAsync("soporte", "UnaClaveLarga2026", "Ana Pérez");

        Assert.True(await _db.HasSuperAdminAsync());
    }

    [Fact]
    public async Task Only_the_last_active_superadmin_is_protected()
    {
        await _db.InitializeAsync();
        await _db.ProvisionSuperAdminAsync("soporte", "UnaClaveLarga2026", "Ana Pérez");
        int first, second;
        await using (var ctx = _db.CreateContext())
        {
            first = ctx.Users.Single(u => u.Username == "soporte").Id;
            var other = new User { Username = "soporte2", FullName = "Luis Soto", Role = UserRoles.SuperAdmin,
                PasswordHash = "x", IsActive = false, CreatedAt = DateTime.UtcNow };
            ctx.Users.Add(other);
            await ctx.SaveChangesAsync();
            second = other.Id;
        }

        // El otro SuperAdmin está inactivo: el primero sigue siendo el último activo.
        Assert.True(await _db.IsLastActiveSuperAdminAsync(first));
        Assert.False(await _db.IsLastActiveSuperAdminAsync(second));

        await using (var ctx = _db.CreateContext())
        {
            ctx.Users.Single(u => u.Id == second).IsActive = true;
            await ctx.SaveChangesAsync();
        }
        Assert.False(await _db.IsLastActiveSuperAdminAsync(first));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
