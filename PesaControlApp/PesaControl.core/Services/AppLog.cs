namespace PesaControl.Core.Services;

/// <summary>Nivel de una entrada del registro.</summary>
public enum AppLogLevel
{
    Warning,
    Error
}

/// <summary>
/// Una entrada del registro. <see cref="Source"/> nombra el equipo concreto (p. ej. "Báscula 1")
/// cuando el error es de un equipo; así el aviso en pantalla se puede dar por resuelto al reconectarlo.
/// </summary>
public sealed record AppLogEntry(DateTime Time, AppLogLevel Level, string Area, string Message, string? Source = null);

/// <summary>
/// Registro de errores de la aplicación: un archivo de texto por día en
/// %LocalAppData%\PesaControl\Logs. Se usa para los fallos que no deben pasar desapercibidos
/// (por ejemplo, una foto que no se pudo guardar). Cada entrada se publica además en
/// <see cref="Logged"/>, que la franja de avisos de la ventana principal muestra al operador.
/// </summary>
public static class AppLog
{
    private static readonly object Gate = new();

    /// <summary>Mismo error repetido dentro de este plazo: se avisa en pantalla pero no se vuelve a escribir en el archivo.</summary>
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(30);

    private static string? _lastLine;
    private static DateTime _lastWrite;

    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PesaControl", "Logs");

    public static string CurrentFile => Path.Combine(Directory, $"pesacontrol-{DateTime.Now:yyyy-MM-dd}.log");

    /// <summary>Cada error o aviso registrado. Puede llegar desde cualquier hilo.</summary>
    public static event Action<AppLogEntry>? Logged;

    public static void Error(string area, string message, Exception? ex = null)
        => Write(AppLogLevel.Error, area, null, ex is null ? message : $"{message} ({ex.GetType().Name}: {ex.Message})");

    public static void Warning(string area, string message) => Write(AppLogLevel.Warning, area, null, message);

    /// <summary>Error de un equipo concreto (báscula, barrera, semáforo, cámara, DVR).</summary>
    public static void DeviceError(string area, string source, string message)
        => Write(AppLogLevel.Error, area, source, message);

    private static void Write(AppLogLevel level, string area, string? source, string message)
    {
        var now = DateTime.Now;
        var tag = level == AppLogLevel.Error ? "ERROR" : "AVISO";
        var where = string.IsNullOrEmpty(source) ? area : $"{area} ({source})";
        var body = $"[{tag}] {where}: {message}";
        var line = $"{now:yyyy-MM-dd HH:mm:ss} {body}{Environment.NewLine}";
        try
        {
            lock (Gate)
            {
                // Un equipo desconectado repite el mismo error cada pocos segundos: no llenar el archivo.
                var repeated = body == _lastLine && now - _lastWrite < RepeatWindow;
                if (!repeated)
                {
                    System.IO.Directory.CreateDirectory(Directory);
                    File.AppendAllText(CurrentFile, line);
                    _lastLine = body;
                    _lastWrite = now;
                }
            }
        }
        catch (Exception writeError)
        {
            // Si ni siquiera se puede escribir el registro (disco lleno, sin permisos), queda al menos en la salida de depuración.
            System.Diagnostics.Debug.WriteLine($"No se pudo escribir el registro: {writeError.Message}. {line}");
        }

        try
        {
            Logged?.Invoke(new AppLogEntry(now, level, area, message, source));
        }
        catch (Exception notifyError)
        {
            // Un fallo al mostrar el aviso nunca debe romper a quien registró el error.
            System.Diagnostics.Debug.WriteLine($"No se pudo avisar del error: {notifyError.Message}");
        }
    }
}
