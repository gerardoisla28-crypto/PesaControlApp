using System.Net;
using System.Net.Security;
using System.Security.Cryptography;

namespace PesaControl.Data.Services.Erp;

/// <summary>Cliente HTTP para los ERP: cookies de sesión y, si se configuró, certificado propio aceptado por huella.</summary>
public static class ErpHttp
{
    public static HttpClient Create(Uri baseAddress, string? certificateSha256, CookieContainer cookies, TimeSpan? timeout = null)
    {
        var pinned = NormalizeThumbprint(certificateSha256);
        var handler = new SocketsHttpHandler
        {
            CookieContainer = cookies,
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, errors) =>
        {
            if (errors == SslPolicyErrors.None) return true;
            // Servidores SAP internos suelen usar un certificado autofirmado: se acepta solo el que tiene la huella
            // configurada, nunca cualquiera.
            if (pinned.Length == 0 || cert is null) return false;
            return NormalizeThumbprint(Convert.ToHexString(SHA256.HashData(cert.GetRawCertData()))) == pinned;
        };

        return new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = baseAddress,
            Timeout = timeout ?? TimeSpan.FromSeconds(60)
        };
    }

    public static string NormalizeThumbprint(string? value)
        => new string((value ?? "").Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();

    /// <summary>Comillas simples dobladas para un literal de texto de OData.</summary>
    public static string ODataString(string value) => "'" + value.Replace("'", "''") + "'";

    public static bool IsTransient(HttpStatusCode code)
        => code is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)code >= 500;
}
