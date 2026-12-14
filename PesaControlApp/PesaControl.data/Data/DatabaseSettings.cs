namespace PesaControl.Data.Data;

public static class DatabaseSettings
{
    public const string PathEnvironmentVariable = "PESACONTROL_DB_PATH";
    public const string PhotosEnvironmentVariable = "PESACONTROL_PHOTOS_PATH";

    // El almacén local del puesto vive fuera de la carpeta del ejecutable, para que sobreviva a las actualizaciones.
    public static string GetDatabasePath()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(PathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return fromEnvironment;

        return Path.Combine(AppDataDirectory(), "pesacontrol.db");
    }

    // Carpeta raíz de las fotos. Orden: variable de entorno (demo y pruebas), la carpeta configurada en
    // Configuración > Cámaras (puede ser una carpeta compartida del servidor) y, si no hay ninguna, la local.
    public static string GetPhotosDirectory()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(PhotosEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return fromEnvironment;

        return ConfiguredPhotosDirectory ?? DefaultPhotosDirectory;
    }

    public static string DefaultPhotosDirectory => Path.Combine(AppDataDirectory(), "Photos");

    /// <summary>Carpeta elegida en la configuración; la carga <see cref="PhotoStorage.LoadSettingsAsync"/> al iniciar.</summary>
    public static string? ConfiguredPhotosDirectory { get; set; }

    private static string AppDataDirectory()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PesaControl");
}
