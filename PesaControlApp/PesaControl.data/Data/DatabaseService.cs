using Microsoft.EntityFrameworkCore;
using PesaControl.Core.Models;
using PesaControl.Core.Security;

namespace PesaControl.Data.Data;

public class DatabaseService
{
    private readonly string _databasePath;
    private readonly IPasswordHasher _passwordHasher = new Argon2idPasswordHasher();

    public DatabaseService() : this(DatabaseSettings.GetDatabasePath())
    {
    }

    public DatabaseService(string databasePath)
    {
        _databasePath = databasePath;
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_databasePath))!);

        using var context = CreateContext();
        await context.Database.MigrateAsync();
        // WAL permite leer mientras otro hilo escribe (báscula, cámaras y pantallas usan la base a la vez).
        await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

        await MigrateLegacyScaleConfigAsync(context);
        await ProtectStoredSecretsAsync(context);
    }

    // Las contraseñas del DVR guardadas antes del cifrado siguen en texto plano hasta que se vuelven a guardar:
    // marcarlas como modificadas hace que el conversor (SecretProtector) las cifre al instante.
    private static async Task ProtectStoredSecretsAsync(AppDbContext context)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var plain = await context.DvrConfigs
            .FromSqlRaw("SELECT * FROM \"DvrConfigs\" WHERE \"Password\" <> '' AND \"Password\" NOT LIKE 'dpapi:%'")
            .ToListAsync();
        if (plain.Count == 0)
            return;

        foreach (var dvr in plain)
            context.Entry(dvr).Property(d => d.Password).IsModified = true;
        await context.SaveChangesAsync();
    }

    public AppDbContext CreateContext() => new LocalDbContext(_databasePath);

    public const string StationCodeKey = "station_code";

    // El código identifica la serie de tickets de este puesto; vive solo en el almacén local.
    public async Task<string?> GetStationCodeAsync()
    {
        await using var context = CreateContext();
        var value = await context.SystemConfigs
            .Where(c => c.Key == StationCodeKey)
            .Select(c => c.Value)
            .FirstOrDefaultAsync();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public async Task SetStationCodeAsync(string code)
    {
        code = StationCodePolicy.Normalize(code);
        if (!StationCodePolicy.IsValid(code)) throw new ArgumentException(StationCodePolicy.Describe());

        await using var context = CreateContext();
        var config = await context.SystemConfigs.FirstOrDefaultAsync(c => c.Key == StationCodeKey);
        if (config is null)
            context.SystemConfigs.Add(new SystemConfig { Key = StationCodeKey, Value = code });
        else
            config.Value = code;
        await context.SaveChangesAsync();
    }

    // ── Opciones de protocolos configurables ──────────────
    // Se guardan como JSON en SystemConfigs (sin tocar el esquema): clave scale_options_{Id de báscula}.

    private const string ScaleOptionsKeyPrefix = "scale_options_";
    // Estabilidad calculada por la app ("tolerancia;segundos"); sin fila se usan los valores por defecto.
    private const string ScaleStabilityKeyPrefix = "scale_stability_";
    private const int MaxConfigValueLength = 500;

    public async Task LoadScaleOptionsAsync(IEnumerable<ScaleConfig> scales)
    {
        var list = scales.ToList();
        if (list.Count == 0) return;

        var keys = list.Select(s => ScaleOptionsKeyPrefix + s.Id)
            .Concat(list.Select(s => ScaleStabilityKeyPrefix + s.Id)).ToList();
        await using var context = CreateContext();
        var rows = await context.SystemConfigs.Where(c => keys.Contains(c.Key)).ToListAsync();
        var byKey = rows.ToDictionary(r => r.Key, r => r.Value);

        foreach (var scale in list)
        {
            scale.Options = byKey.TryGetValue(ScaleOptionsKeyPrefix + scale.Id, out var json)
                ? ProtocolOptions.FromJson(json)
                : null;
            (scale.StabilityToleranceKg, scale.StabilitySeconds) =
                StabilityDefaults.Parse(byKey.GetValueOrDefault(ScaleStabilityKeyPrefix + scale.Id));
        }
    }

    public async Task SaveScaleOptionsAsync(ScaleConfig scale)
    {
        var key = ScaleOptionsKeyPrefix + scale.Id;
        await using var context = CreateContext();
        var row = await context.SystemConfigs.FirstOrDefaultAsync(c => c.Key == key);

        if (scale.Options is null)
        {
            if (row is not null) context.SystemConfigs.Remove(row);
        }
        else
        {
            var json = scale.Options.ToJson();
            if (json.Length > MaxConfigValueLength)
                throw new InvalidOperationException($"Los parámetros del protocolo son demasiado largos ({json.Length} de {MaxConfigValueLength} caracteres). Acorte los patrones o comandos.");

            if (row is null) context.SystemConfigs.Add(new SystemConfig { Key = key, Value = json });
            else row.Value = json;
        }

        var stabilityKey = ScaleStabilityKeyPrefix + scale.Id;
        var stabilityValue = StabilityDefaults.Format(scale.StabilityToleranceKg, scale.StabilitySeconds);
        var stabilityRow = await context.SystemConfigs.FirstOrDefaultAsync(c => c.Key == stabilityKey);
        if (stabilityRow is null) context.SystemConfigs.Add(new SystemConfig { Key = stabilityKey, Value = stabilityValue });
        else stabilityRow.Value = stabilityValue;

        await context.SaveChangesAsync();
    }

    public async Task DeleteScaleOptionsAsync(int scaleId)
    {
        var keys = new[] { ScaleOptionsKeyPrefix + scaleId, ScaleStabilityKeyPrefix + scaleId };
        await using var context = CreateContext();
        var rows = await context.SystemConfigs.Where(c => keys.Contains(c.Key)).ToListAsync();
        if (rows.Count == 0) return;
        context.SystemConfigs.RemoveRange(rows);
        await context.SaveChangesAsync();
    }

    // ── Módulos adicionales instalados en este puesto ─────────

    public const string ModuleCameraKey = "module_camera";
    public const string ModuleBarrierKey = "module_barrier";
    public const string ModuleTrafficLightKey = "module_traffic_light";
    // Clave anterior (sin pantalla para cambiarla): "false" apagaba barrera y semáforo juntos.
    private const string LegacyControlModuleKey = "module_control_enabled";

    /// <summary>True si ya se eligieron los módulos de este puesto (si no, se preguntan al arrancar).</summary>
    public async Task<bool> HasModuleSelectionAsync()
    {
        await using var context = CreateContext();
        return await context.SystemConfigs.AnyAsync(c =>
            c.Key == ModuleCameraKey || c.Key == ModuleBarrierKey || c.Key == ModuleTrafficLightKey);
    }

    /// <summary>Sin elección guardada se asume todo instalado (así se comportaba la app antes de existir esta opción).</summary>
    public async Task<InstalledModules> GetInstalledModulesAsync()
    {
        await using var context = CreateContext();
        var values = await context.SystemConfigs
            .Where(c => c.Key == ModuleCameraKey || c.Key == ModuleBarrierKey
                     || c.Key == ModuleTrafficLightKey || c.Key == LegacyControlModuleKey)
            .ToDictionaryAsync(c => c.Key, c => c.Value);

        var legacyAccess = !values.TryGetValue(LegacyControlModuleKey, out var legacy) || legacy != "false";
        bool Flag(string key, bool fallback) => values.TryGetValue(key, out var v) ? v == "1" : fallback;

        return new InstalledModules(
            Flag(ModuleCameraKey, true),
            Flag(ModuleBarrierKey, legacyAccess),
            Flag(ModuleTrafficLightKey, legacyAccess));
    }

    public async Task SaveInstalledModulesAsync(InstalledModules modules)
    {
        await using var context = CreateContext();
        foreach (var (key, on) in new[]
                 {
                     (ModuleCameraKey, modules.Camera),
                     (ModuleBarrierKey, modules.Barrier),
                     (ModuleTrafficLightKey, modules.TrafficLight)
                 })
        {
            var row = await context.SystemConfigs.FirstOrDefaultAsync(c => c.Key == key);
            if (row is null) context.SystemConfigs.Add(new SystemConfig { Key = key, Value = on ? "1" : "0" });
            else row.Value = on ? "1" : "0";
        }

        var legacy = await context.SystemConfigs.FirstOrDefaultAsync(c => c.Key == LegacyControlModuleKey);
        if (legacy != null) context.SystemConfigs.Remove(legacy);

        await context.SaveChangesAsync();
    }

    // ── Automatización de barrera y semáforo (de este puesto) ──

    public const string AccessAutomationKey = "access_automation";

    public async Task<AccessAutomationSettings> GetAccessAutomationAsync()
    {
        await using var context = CreateContext();
        var json = await context.SystemConfigs
            .Where(c => c.Key == AccessAutomationKey)
            .Select(c => c.Value)
            .FirstOrDefaultAsync();
        if (string.IsNullOrWhiteSpace(json)) return new AccessAutomationSettings();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<AccessAutomationSettings>(json) ?? new AccessAutomationSettings();
        }
        catch (System.Text.Json.JsonException)
        {
            // Valor dañado: se vuelve a la configuración por defecto (automatización apagada)
            return new AccessAutomationSettings();
        }
    }

    public async Task SaveAccessAutomationAsync(AccessAutomationSettings settings)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(settings.Normalized());
        if (json.Length > MaxConfigValueLength)
            throw new ArgumentException("La configuración de la automatización es demasiado larga (nombre del equipo).");

        await using var context = CreateContext();
        var row = await context.SystemConfigs.FirstOrDefaultAsync(c => c.Key == AccessAutomationKey);
        if (row is null) context.SystemConfigs.Add(new SystemConfig { Key = AccessAutomationKey, Value = json });
        else row.Value = json;
        await context.SaveChangesAsync();
    }

    // ── Reglas de peso por eje (D.S. MOP 158) ─────────────
    // Varias filas cortas en SystemConfigs (la columna admite 500 caracteres): mop_settings con los datos
    // generales, y una fila por grupo de eje (mop_group_N) y por rodado (mop_rodado_N).

    private const string MopSettingsKey = "mop_settings";
    private const string MopGroupPrefix = "mop_group_";
    private const string MopRodadoPrefix = "mop_rodado_";

    private sealed record MopGeneral(bool Enabled, decimal MaxGrossKg, decimal MaxGrossToleranceKg);

    /// <summary>Sin nada guardado devuelve la tabla de fábrica, con el control apagado.</summary>
    public async Task<MopSettings> GetMopSettingsAsync()
    {
        await using var context = CreateContext();
        var rows = await context.SystemConfigs
            .Where(c => c.Key == MopSettingsKey || c.Key.StartsWith(MopGroupPrefix) || c.Key.StartsWith(MopRodadoPrefix))
            .ToListAsync();

        var general = rows.FirstOrDefault(r => r.Key == MopSettingsKey);
        if (general is null) return MopSettings.CreateDefault();

        try
        {
            var g = System.Text.Json.JsonSerializer.Deserialize<MopGeneral>(general.Value);
            static int Index(string key, string prefix) => int.TryParse(key[prefix.Length..], out var i) ? i : int.MaxValue;

            return new MopSettings
            {
                Enabled = g?.Enabled ?? false,
                MaxGrossKg = g?.MaxGrossKg ?? 45_000m,
                MaxGrossToleranceKg = g?.MaxGrossToleranceKg ?? 0m,
                Groups = rows.Where(r => r.Key.StartsWith(MopGroupPrefix))
                    .OrderBy(r => Index(r.Key, MopGroupPrefix))
                    .Select(r => System.Text.Json.JsonSerializer.Deserialize<AxleGroupRule>(r.Value))
                    .OfType<AxleGroupRule>().ToList(),
                Rodados = rows.Where(r => r.Key.StartsWith(MopRodadoPrefix))
                    .OrderBy(r => Index(r.Key, MopRodadoPrefix))
                    .Select(r => System.Text.Json.JsonSerializer.Deserialize<RodadoConfig>(r.Value))
                    .OfType<RodadoConfig>().ToList()
            };
        }
        catch (System.Text.Json.JsonException ex)
        {
            Core.Services.AppLog.Error("MOP", "Configuración de ejes dañada; se usa la de fábrica", ex);
            return MopSettings.CreateDefault();
        }
    }

    public async Task SaveMopSettingsAsync(MopSettings settings)
    {
        var values = new List<(string Key, string Value)>
        {
            (MopSettingsKey, System.Text.Json.JsonSerializer.Serialize(new MopGeneral(settings.Enabled, settings.MaxGrossKg, settings.MaxGrossToleranceKg)))
        };
        values.AddRange(settings.Groups.Select((g, i) => (MopGroupPrefix + i, System.Text.Json.JsonSerializer.Serialize(g))));
        values.AddRange(settings.Rodados.Select((r, i) => (MopRodadoPrefix + i, System.Text.Json.JsonSerializer.Serialize(r))));

        var tooLong = values.FirstOrDefault(v => v.Value.Length > MaxConfigValueLength);
        if (tooLong.Key is not null)
            throw new ArgumentException("Un nombre o descripción es demasiado largo. Acórtelo e intente de nuevo.");

        await using var context = CreateContext();
        await using var tx = await context.Database.BeginTransactionAsync();
        var old = await context.SystemConfigs
            .Where(c => c.Key == MopSettingsKey || c.Key.StartsWith(MopGroupPrefix) || c.Key.StartsWith(MopRodadoPrefix))
            .ToListAsync();
        context.SystemConfigs.RemoveRange(old);
        await context.SaveChangesAsync();
        context.SystemConfigs.AddRange(values.Select(v => new SystemConfig { Key = v.Key, Value = v.Value }));
        await context.SaveChangesAsync();
        await tx.CommitAsync();
    }

    // ── Preferencias simples de este puesto (sí/no) ──────────

    public async Task<bool> GetFlagAsync(string key, bool defaultValue)
    {
        await using var context = CreateContext();
        var value = await context.SystemConfigs
            .Where(c => c.Key == key)
            .Select(c => c.Value)
            .FirstOrDefaultAsync();
        return value is null ? defaultValue : value == "1";
    }

    public async Task SetFlagAsync(string key, bool value)
    {
        await using var context = CreateContext();
        var row = await context.SystemConfigs.FirstOrDefaultAsync(c => c.Key == key);
        if (row is null) context.SystemConfigs.Add(new SystemConfig { Key = key, Value = value ? "1" : "0" });
        else row.Value = value ? "1" : "0";
        await context.SaveChangesAsync();
    }

    // ── Preferencias de texto de este puesto ─────────────────

    public async Task<string?> GetSettingAsync(string key)
    {
        await using var context = CreateContext();
        return await context.SystemConfigs
            .Where(c => c.Key == key)
            .Select(c => c.Value)
            .FirstOrDefaultAsync();
    }

    /// <summary>Guarda el valor; con null o vacío borra la preferencia.</summary>
    public async Task SetSettingAsync(string key, string? value)
    {
        if (value is { Length: > MaxConfigValueLength })
            throw new ArgumentException($"El valor es demasiado largo ({value.Length} de {MaxConfigValueLength} caracteres).");

        await using var context = CreateContext();
        var row = await context.SystemConfigs.FirstOrDefaultAsync(c => c.Key == key);
        if (string.IsNullOrWhiteSpace(value))
        {
            if (row is not null) context.SystemConfigs.Remove(row);
        }
        else if (row is null) context.SystemConfigs.Add(new SystemConfig { Key = key, Value = value });
        else row.Value = value;
        await context.SaveChangesAsync();
    }

    // ── Módulo SAP ──────────────────────────────────────────

    public const string SapLicenseKey = "license_sap";

    /// <summary>Clave de activación del módulo «Varios productos por pesaje».</summary>
    public const string MultiProductLicenseKey = "license_productos";

    /// <summary>"1" si el SuperAdmin habilitó el módulo en Pesaje (viene apagado).</summary>
    public const string MultiProductEnabledKey = "module_multi_product_enabled";
    private const string SapPrefix = "sap_";

    public async Task<SapSettings> GetSapSettingsAsync()
    {
        await using var context = CreateContext();
        var values = await context.SystemConfigs
            .Where(c => c.Key.StartsWith(SapPrefix))
            .ToDictionaryAsync(c => c.Key, c => c.Value);

        string Text(string name) => values.TryGetValue(SapPrefix + name, out var v) ? v ?? "" : "";
        bool Flag(string name, bool fallback) => values.TryGetValue(SapPrefix + name, out var v) ? v == "1" : fallback;

        return new SapSettings
        {
            Enabled = Flag("enabled", false),
            Edition = Enum.TryParse<SapEdition>(Text("edition"), out var edition) ? edition : SapEdition.BusinessOne,
            ServiceUrl = Text("url"),
            CompanyDb = Text("company_db"),
            Client = Text("client"),
            UserName = Text("user"),
            Password = Security.SecretProtector.Unprotect(Text("password")),
            WarehouseCode = Text("warehouse"),
            Plant = Text("plant"),
            StorageLocation = Text("storage_location"),
            Unit = Enum.TryParse<SapQuantityUnit>(Text("unit"), out var unit) ? unit : SapQuantityUnit.Kilograms,
            CertificateThumbprint = Text("cert_sha256"),
            SendReceipts = Flag("send_receipts", true),
            SendDispatches = Flag("send_dispatches", true)
        };
    }

    public async Task SaveSapSettingsAsync(SapSettings settings)
    {
        var values = new Dictionary<string, string>
        {
            ["enabled"] = settings.Enabled ? "1" : "0",
            ["edition"] = settings.Edition.ToString(),
            ["url"] = settings.ServiceUrl.Trim(),
            ["company_db"] = settings.CompanyDb.Trim(),
            ["client"] = settings.Client.Trim(),
            ["user"] = settings.UserName.Trim(),
            ["password"] = Security.SecretProtector.Protect(settings.Password),
            ["warehouse"] = settings.WarehouseCode.Trim(),
            ["plant"] = settings.Plant.Trim(),
            ["storage_location"] = settings.StorageLocation.Trim(),
            ["unit"] = settings.Unit.ToString(),
            ["cert_sha256"] = settings.CertificateThumbprint.Trim(),
            ["send_receipts"] = settings.SendReceipts ? "1" : "0",
            ["send_dispatches"] = settings.SendDispatches ? "1" : "0"
        };
        foreach (var (name, value) in values)
        {
            if (value.Length > MaxConfigValueLength)
                throw new ArgumentException($"El valor de {name} es demasiado largo ({value.Length} de {MaxConfigValueLength} caracteres).");
        }

        await using var context = CreateContext();
        var rows = await context.SystemConfigs.Where(c => c.Key.StartsWith(SapPrefix)).ToListAsync();
        foreach (var (name, value) in values)
        {
            var key = SapPrefix + name;
            var row = rows.FirstOrDefault(r => r.Key == key);
            if (row is null) context.SystemConfigs.Add(new SystemConfig { Key = key, Value = value });
            else row.Value = value;
        }
        await context.SaveChangesAsync();
    }

    // ── Preferencias numéricas de este puesto ──────────────

    public async Task<int> GetIntAsync(string key, int defaultValue)
    {
        await using var context = CreateContext();
        var value = await context.SystemConfigs
            .Where(c => c.Key == key)
            .Select(c => c.Value)
            .FirstOrDefaultAsync();
        return int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : defaultValue;
    }

    public async Task SetIntAsync(string key, int value)
    {
        var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await using var context = CreateContext();
        var row = await context.SystemConfigs.FirstOrDefaultAsync(c => c.Key == key);
        if (row is null) context.SystemConfigs.Add(new SystemConfig { Key = key, Value = text });
        else row.Value = text;
        await context.SaveChangesAsync();
    }

    public async Task<bool> HasSuperAdminAsync()
    {
        await using var context = CreateContext();
        return await context.Users.AnyAsync(u => u.Role == UserRoles.SuperAdmin);
    }

    public async Task<bool> HasAnyUserAsync()
    {
        await using var context = CreateContext();
        return await context.Users.AnyAsync();
    }

    /// <summary>
    /// True si el usuario es el único SuperAdmin activo: quitarle el rol, desactivarlo o borrarlo dejaría
    /// el sistema sin nadie que pueda configurarlo.
    /// </summary>
    public async Task<bool> IsLastActiveSuperAdminAsync(int userId)
    {
        await using var context = CreateContext();
        var user = await context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null || user.Role != UserRoles.SuperAdmin || !user.IsActive)
            return false;
        return !await context.Users.AnyAsync(u => u.Id != userId && u.Role == UserRoles.SuperAdmin && u.IsActive);
    }

    public async Task<bool> HasAdminAsync()
    {
        await using var context = CreateContext();
        return await context.Users.AnyAsync(u => u.Role == UserRoles.Admin);
    }

    public async Task CreateInitialAdminAsync(string username, string password, string fullName = "")
    {
        ValidateCredentials(UserRoles.Admin, username, password);
        await using var context = CreateContext();
        if (await context.Users.AnyAsync(u => u.Role == UserRoles.Admin))
            throw new InvalidOperationException("Ya existe un administrador de cliente.");
        if (await context.Users.AnyAsync(u => u.Username == username))
            throw new InvalidOperationException("Ya existe un usuario con ese nombre.");

        context.Users.Add(new User { Username = username, FullName = fullName, Role = UserRoles.Admin,
            PasswordHash = _passwordHasher.Hash(password), IsActive = true, CreatedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
    }

    public async Task ProvisionSuperAdminAsync(string username, string password, string fullName = "")
    {
        ValidateCredentials(UserRoles.SuperAdmin, username, password);
        await using var context = CreateContext();
        if (await context.Users.AnyAsync(u => u.Role == UserRoles.SuperAdmin))
            throw new InvalidOperationException("Ya existe un superadministrador. Use el procedimiento de restablecimiento autorizado.");
        if (await context.Users.AnyAsync(u => u.Username == username))
            throw new InvalidOperationException("Ya existe un usuario con ese nombre.");

        context.Users.Add(new User { Username = username, FullName = fullName, Role = UserRoles.SuperAdmin,
            PasswordHash = _passwordHasher.Hash(password), IsActive = true, CreatedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
    }

    private static void ValidateCredentials(string role, string username, string password)
    {
        if (!UsernamePolicy.IsValid(username)) throw new ArgumentException(UsernamePolicy.Describe());
        if (!PasswordPolicy.IsValid(role, password)) throw new ArgumentException(PasswordPolicy.Describe(role));
    }

    private async Task MigrateLegacyScaleConfigAsync(AppDbContext context)
    {
        if (await context.ScaleConfigs.AnyAsync())
            return;

        var configs = await context.SystemConfigs.ToListAsync();
        var dict = configs.ToDictionary(c => c.Key, c => c.Value);

        // Sin configuración antigua no hay nada que migrar: no se crea ninguna báscula por defecto.
        if (!dict.ContainsKey("weighing_protocol") && !dict.ContainsKey("serial_port"))
            return;

        var scale = new ScaleConfig
        {
            Name = "Báscula 1",
            IsActive = true,
            SortOrder = 0,
            ProtocolType = dict.GetValueOrDefault("weighing_protocol") switch
            {
                "modbus_tcp" => ProtocolType.ModbusTcp,
                "modbus_rtu" => ProtocolType.ModbusRtu,
                "sensoc" => ProtocolType.Sensoc,
                _ => ProtocolType.Serial
            },
            PortName = dict.GetValueOrDefault("serial_port", "COM1"),
            BaudRate = int.TryParse(dict.GetValueOrDefault("serial_baudrate"), out var br) ? br : 9600,
            Parity = int.TryParse(dict.GetValueOrDefault("serial_parity"), out var p) ? p : 0,
            DataBits = int.TryParse(dict.GetValueOrDefault("serial_databits"), out var db) ? db : 8,
            StopBits = int.TryParse(dict.GetValueOrDefault("serial_stopbits"), out var sb) ? sb : 1,
            IpAddress = dict.GetValueOrDefault("ip_address", ""),
            TcpPort = int.TryParse(dict.GetValueOrDefault("tcp_port"), out var tp) ? tp : 502,
            SlaveId = (byte)(int.TryParse(dict.GetValueOrDefault("modbus_slaveid"), out var si) ? si : 1),
            RegisterAddress = (ushort)(int.TryParse(dict.GetValueOrDefault("modbus_register"), out var ra) ? ra : 0),
            ReadIntervalMs = int.TryParse(dict.GetValueOrDefault("read_interval_ms"), out var ri) ? ri : 200
        };

        context.ScaleConfigs.Add(scale);
        await context.SaveChangesAsync();
    }
}
