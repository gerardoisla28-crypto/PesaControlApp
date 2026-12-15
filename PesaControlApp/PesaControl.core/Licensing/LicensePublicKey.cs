namespace PesaControl.Core.Licensing;

/// <summary>
/// Clave pública del fabricante para verificar las claves de activación.
/// Se reemplaza con <c>dotnet run --project PesaControl.LicenseTool -- keygen</c>, que crea el par de claves
/// fuera del repositorio y escribe aquí la pública. La privada nunca se sube a GitHub.
/// La clave que viene de fábrica es provisoria y su privada se descartó: ninguna clave de activación la cumple
/// hasta que se ejecute keygen.
/// </summary>
internal static class LicensePublicKey
{
    // KEY-BEGIN
    public const string Spki = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEAPO9zCRIVzeDqofjE26ioJf3fYxq9aWmElo8zR6GhDvd1YvN0+XUMHplZON0WRHN3gcriw9lfFyyf2JyFzNiYQ==";
    // KEY-END
}
