using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using PesaControl.Core.Models;

namespace PesaControl.Data.Services.Erp;

/// <summary>
/// SAP Business One por Service Layer (REST/JSON, <c>/b1s/v1</c>).
/// Recepción: Entrada de mercancías (PurchaseDeliveryNotes), contra la orden de compra si se indicó su número.
/// Despacho: Entrega (DeliveryNotes), contra el pedido de cliente si se indicó su número.
/// El número de ticket va en NumAtCard (referencia del socio de negocio), que además sirve para no duplicar.
/// </summary>
public sealed class SapB1Connector : IErpConnector
{
    private const int PurchaseOrderObject = 22;
    private const int SalesOrderObject = 17;

    private readonly SapSettings _settings;
    private readonly HttpClient _http;
    private bool _loggedIn;

    public string Target => "sap-b1";

    public SapB1Connector(SapSettings settings, HttpMessageHandler? handler = null)
    {
        _settings = settings;
        var baseUri = BuildBaseUri(settings.ServiceUrl);
        _http = handler is null
            ? ErpHttp.Create(baseUri, settings.CertificateThumbprint, new CookieContainer())
            : new HttpClient(handler, disposeHandler: false) { BaseAddress = baseUri };
    }

    /// <summary>Acepta "https://servidor:50000", con o sin "/b1s/v1" o "/b1s/v2".</summary>
    public static Uri BuildBaseUri(string serviceUrl)
    {
        var url = (serviceUrl ?? "").Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
            throw new ErpException("La dirección del Service Layer no es válida (ejemplo: https://servidor-sap:50000).", transient: false);
        if (!url.Contains("/b1s/", StringComparison.OrdinalIgnoreCase)) url += "/b1s/v1";
        return new Uri(url + "/");
    }

    public async Task<string> TestConnectionAsync(CancellationToken ct)
    {
        await LoginAsync(ct);
        var json = await GetAsync("Warehouses?$select=WarehouseCode,WarehouseName&$top=1", ct);
        var hasWarehouses = json["value"] is JsonArray { Count: > 0 };
        return $"Conexión correcta con la empresa {_settings.CompanyDb}." + (hasWarehouses ? "" : " Aviso: no se encontraron almacenes.");
    }

    public async Task<ErpSendResult> SendAsync(WeighingRecord record, CancellationToken ct)
    {
        var receipt = record.MovementType == MovementType.Receipt;
        if (record.MovementType == MovementType.None)
            return ErpSendResult.Review("El pesaje no indica si es recepción o despacho.");

        var entity = receipt ? "PurchaseDeliveryNotes" : "DeliveryNotes";
        var docName = receipt ? "Entrada de mercancías" : "Entrega";
        var ticket = record.TicketNumber;

        await LoginAsync(ct);

        // Idempotencia: si un intento anterior llegó a SAP pero no recibimos la respuesta, el documento ya existe.
        var existing = await GetAsync($"{entity}?$select=DocEntry,DocNum&$filter=NumAtCard eq {ErpHttp.ODataString(ticket)}", ct);
        if (existing["value"] is JsonArray { Count: > 0 } found)
            return ErpSendResult.Ok($"{docName} N° {found[0]?["DocNum"]} (ya existía)");

        var lines = ErpLines.For(record);
        if (_settings.ToSapQuantity(record.NetWeight) <= 0 || lines.Any(l => _settings.ToSapQuantity(l.Kg) <= 0))
            return ErpSendResult.Review("El peso neto es cero.");
        var mixed = lines.Count > 1;

        var body = new JsonObject
        {
            ["DocDate"] = (record.WeighOutTime ?? record.WeighInTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["NumAtCard"] = ticket,
            ["Comments"] = BuildComments(record, mixed ? lines : null)
        };

        var documentLines = new JsonArray();
        var reference = record.ErpDocumentRef?.Trim();
        if (!string.IsNullOrEmpty(reference))
        {
            // Contra la orden o el pedido: cada producto se registra en su línea abierta del documento.
            string? cardCode = null;
            foreach (var l in lines)
            {
                if (mixed && l.ErpCode is null)
                    return ErpSendResult.Review($"Falta el código SAP del producto \"{l.ProductName}\" (Catálogos): en una carga mixta cada producto lo necesita.");
                var (baseDoc, error) = await FindBaseLineAsync(receipt, reference, l.ErpCode, ct);
                if (baseDoc is null) return ErpSendResult.Review(error!);
                cardCode = baseDoc.Value.CardCode;
                documentLines.Add(new JsonObject
                {
                    ["BaseType"] = receipt ? PurchaseOrderObject : SalesOrderObject,
                    ["BaseEntry"] = baseDoc.Value.DocEntry,
                    ["BaseLine"] = baseDoc.Value.LineNum,
                    ["Quantity"] = _settings.ToSapQuantity(l.Kg)
                });
            }
            body["CardCode"] = cardCode;
        }
        else
        {
            var cardCode = record.Company?.ErpCode?.Trim();
            if (string.IsNullOrEmpty(cardCode))
                return ErpSendResult.Review($"Falta el código SAP de la empresa \"{record.Company?.Name}\" (Catálogos) o el número de {(receipt ? "orden de compra" : "pedido")}.");
            body["CardCode"] = cardCode;
            foreach (var l in lines)
            {
                if (l.ErpCode is null)
                    return ErpSendResult.Review($"Falta el código SAP del producto \"{l.ProductName}\" (Catálogos).");
                var line = new JsonObject { ["ItemCode"] = l.ErpCode, ["Quantity"] = _settings.ToSapQuantity(l.Kg) };
                if (!string.IsNullOrWhiteSpace(_settings.WarehouseCode)) line["WarehouseCode"] = _settings.WarehouseCode.Trim();
                documentLines.Add(line);
            }
        }
        body["DocumentLines"] = documentLines;

        var created = await PostAsync(entity, body, ct);
        return ErpSendResult.Ok($"{docName} N° {created["DocNum"]}");
    }

    private async Task<((int DocEntry, int LineNum, string CardCode)?, string?)> FindBaseLineAsync(
        bool receipt, string reference, string? itemCode, CancellationToken ct)
    {
        var docLabel = receipt ? "orden de compra" : "pedido de cliente";
        if (!int.TryParse(reference, NumberStyles.None, CultureInfo.InvariantCulture, out var docNum))
            return (null, $"El número de {docLabel} \"{reference}\" no es válido: en SAP Business One es solo números.");

        var entity = receipt ? "PurchaseOrders" : "Orders";
        var json = await GetAsync($"{entity}?$select=DocEntry,DocNum,CardCode,DocumentStatus,DocumentLines&$filter=DocNum eq {docNum}", ct);
        if (json["value"] is not JsonArray { Count: > 0 } docs || docs[0] is not JsonObject doc)
            return (null, $"No existe la {docLabel} N° {docNum} en SAP.");

        if (doc["DocumentStatus"]?.GetValue<string>() is "bost_Close")
            return (null, $"La {docLabel} N° {docNum} está cerrada en SAP.");

        var openLines = (doc["DocumentLines"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(l => l["LineStatus"]?.GetValue<string>() is not "bost_Close")
            .ToList();
        var matches = string.IsNullOrEmpty(itemCode)
            ? openLines
            : openLines.Where(l => string.Equals(l["ItemCode"]?.GetValue<string>(), itemCode, StringComparison.OrdinalIgnoreCase)).ToList();

        if (matches.Count == 0)
            return (null, string.IsNullOrEmpty(itemCode)
                ? $"La {docLabel} N° {docNum} no tiene líneas abiertas."
                : $"La {docLabel} N° {docNum} no tiene una línea abierta del artículo {itemCode}.");
        if (matches.Count > 1 && string.IsNullOrEmpty(itemCode))
            return (null, $"La {docLabel} N° {docNum} tiene varias líneas: indique el código SAP del producto en Catálogos.");

        var lineObj = matches[0];
        return ((doc["DocEntry"]!.GetValue<int>(), lineObj["LineNum"]!.GetValue<int>(), doc["CardCode"]!.GetValue<string>()), null);
    }

    private static string BuildComments(WeighingRecord r, IReadOnlyList<ErpLine>? mixedLines = null)
    {
        var parts = new List<string> { $"{AppBrand.Name} ticket {r.TicketNumber}" };
        if (!string.IsNullOrWhiteSpace(r.LicensePlate)) parts.Add($"patente {r.LicensePlate}");
        if (!string.IsNullOrWhiteSpace(r.DispatchGuide)) parts.Add($"guía {r.DispatchGuide}");
        parts.Add(string.Create(CultureInfo.InvariantCulture, $"bruto {r.GrossKg ?? 0m:0.###} kg, tara {r.TareKg ?? 0m:0.###} kg, neto {r.NetWeight:0.###} kg"));
        if (mixedLines is not null) parts.Add("carga mixta: " + ErpLines.Describe(mixedLines));
        var text = string.Join(", ", parts);
        return text.Length > 254 ? text[..254] : text;
    }

    // ── Sesión y HTTP ────────────────────────────────────────

    private async Task LoginAsync(CancellationToken ct)
    {
        if (_loggedIn) return;
        if (string.IsNullOrWhiteSpace(_settings.CompanyDb) || string.IsNullOrWhiteSpace(_settings.UserName))
            throw new ErpException("Falta la base de datos de la empresa o el usuario de SAP (Configuración › SAP).", transient: false);

        using var response = await _http.PostAsJsonAsync("Login", new
        {
            CompanyDB = _settings.CompanyDb.Trim(),
            UserName = _settings.UserName.Trim(),
            Password = _settings.Password
        }, ct);

        if (!response.IsSuccessStatusCode)
        {
            var message = await ReadErrorAsync(response, ct);
            // Credenciales malas: se reintenta igual con espera (puede que estén cambiando la clave), pero se avisa.
            throw new ErpException($"SAP rechazó el inicio de sesión: {message}", transient: true);
        }
        _loggedIn = true;
    }

    private async Task<JsonNode> GetAsync(string path, CancellationToken ct)
    {
        using var response = await SendWithReloginAsync(() => new HttpRequestMessage(HttpMethod.Get, path), ct);
        return await ReadJsonAsync(response, ct);
    }

    private async Task<JsonNode> PostAsync(string path, JsonObject body, CancellationToken ct)
    {
        var json = body.ToJsonString();
        using var response = await SendWithReloginAsync(() => new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        }, ct);
        return await ReadJsonAsync(response, ct);
    }

    // La sesión de Service Layer vence a los 30 minutos sin uso: ante un 401 se vuelve a entrar una vez.
    private async Task<HttpResponseMessage> SendWithReloginAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        var response = await _http.SendAsync(build(), ct);
        if (response.StatusCode != HttpStatusCode.Unauthorized) return response;

        response.Dispose();
        _loggedIn = false;
        await LoginAsync(ct);
        return await _http.SendAsync(build(), ct);
    }

    private static async Task<JsonNode> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            var message = await ReadErrorAsync(response, ct);
            throw new ErpException($"SAP respondió {(int)response.StatusCode}: {message}", ErpHttp.IsTransient(response.StatusCode));
        }
        var text = await response.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text) ?? new JsonObject();
    }

    /// <summary>Mensaje de error de Service Layer: v1 trae message.value, v2 trae message como texto.</summary>
    internal static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        try
        {
            var error = JsonNode.Parse(text)?["error"];
            var message = error?["message"];
            var value = message is JsonObject ? message["value"]?.GetValue<string>() : message?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(value))
                return error?["code"] is { } code ? $"{value} (código {code})" : value;
        }
        catch (JsonException) { }
        catch (InvalidOperationException) { }
        return string.IsNullOrWhiteSpace(text) ? response.ReasonPhrase ?? "sin detalle" : text.Length > 300 ? text[..300] : text;
    }

    public async ValueTask DisposeAsync()
    {
        if (_loggedIn)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var _ = await _http.PostAsync("Logout", null, cts.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
        }
        _http.Dispose();
    }
}
