namespace PesaControl.Core.Services;

/// <summary>
/// Registro de errores de la aplicación: un archivo de texto por día en
/// %LocalAppData%\PesaControl\Logs. Se usa para los fallos que no deben pasar desapercibidos
/// (por ejemplo, una foto que no se pudo guardar) además del aviso en pantalla.
/// </summary>
public static class AppLog
{
    private static readonly object Gate = new();

    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PesaControl", "Logs");

    public static string CurrentFile => Path.Combine(Directory, $"pesacontrol-{DateTime.Now:yyyy-MM-dd}.log");

    public static void Error(string area, string message, Exception? ex = null)
        => Write("ERROR", area, ex is null ? message : $"{message} ({ex.GetType().Name}: {ex.Message})");

    public static void Warning(string area, string message) => Write("AVISO", area, message);

    private static void Write(string level, string area, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {area}: {message}{Environment.NewLine}";
        try
        {
            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                File.AppendAllText(CurrentFile, line);
            }
        }
        catch (Exception writeError)
        {
            // Si ni siquiera se puede escribir el registro (disco lleno, sin permisos), queda al menos en la salida de depuración.
            System.Diagnostics.Debug.WriteLine($"No se pudo escribir el registro: {writeError.Message}. {line}");
        }
    }
}
