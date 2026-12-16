using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using PesaControl.Core.Models;

namespace PesaControl.Data.Services.Erp;

/// <summary>
/// SAP S/4HANA por las API OData v2 estándar (las que SAP publica en api.sap.com):
/// <list type="bullet">
/// <item>Recepción: documento de material (API_MATERIAL_DOCUMENT_SRV), movimiento 101 contra la posición de la orden de
/// compra (API_PURCHASEORDER_PROCESS_SRV) o 501 sin orden.</item>
/// <item>Despacho: cantidad real en la entrega de salida y contabilización de la salida de mercancía
/// (API_OUTBOUND_DELIVERY_SRV;v=0002). En S/4HANA el despacho necesita el número de la entrega.</item>
/// </list>
/// El ticket va en el texto de cabecera del documento de material, que sirve para no duplicar.
/// El usuario técnico necesita los roles de comunicación de esas API (lo configura el equipo SAP del cliente).
/// </summary>
public sealed class SapS4Connector : IErpConnector
{
    private const string MaterialDocumentPath = "sap/opu/odata/sap/API_MATERIAL_DOCUMENT_SRV/";
    private const string PurchaseOrderPath = "sap/opu/odata/sap/API_PURCHASEORDER_PROCESS_SRV/";
    private const string DeliveryPath = "sap/opu/odata/sap/API_OUTBOUND_DELIVERY_SRV;v=0002/";

    private readonly SapSettings _settings;
    private readonly HttpClient _http;
    private string? _csrfToken;

    public string Target => "sap-s4";

    public SapS4Connector(SapSettings settings, HttpMessageHandler? handler = null)
    {
        _settings = settings;
        var baseUri = BuildBaseUri(settings.ServiceUrl);
        _http = handler is null
            ? ErpHttp.Create(baseUri, settings.CertificateThumbprint, new CookieContainer())
            : new HttpClient(handler, disposeHandler: false) { BaseAddress = baseUri };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.UserName.Trim()}:{settings.Password}")));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <summary>Acepta "https://servidor" o "https://servidor:44300", con o sin "/" final; quita una ruta /sap/opu/… si se pegó.</summary>
    public static Uri BuildBaseUri(string serviceUrl)
    {
        var url = (serviceUrl ?? "").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
            throw new ErpException("La dirección de S/4HANA no es válida (ejemplo: https://s4.empresa.cl).", transient: false);
        return new Uri(parsed.GetLeftPart(UriPartial.Authority) + "/");
    }

    private string Query(string path, string? query = null)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(query)) parts.Add(query);
        if (!string.IsNullOrWhiteSpace(_settings.Client)) parts.Add("sap-client=" + Uri.EscapeDataString(_settings.Client.Trim()));
        return parts.Count == 0 ? path : path + "?" + string.Join("&", parts);
    }

    public async Task<string> TestConnectionAsync(CancellationToken ct)
    {
        await FetchCsrfTokenAsync(ct);
        return "Conexión correcta con S/4HANA" + (string.IsNullOrWhiteSpace(_settings.Client) ? "." : $" (mandante {_settings.Client}).");
    }

    public async Task<ErpSendResult> SendAsync(WeighingRecord record, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_settings.Plant) || string.IsNullOrWhiteSpace(_settings.StorageLocation))
            return ErpSendResult.Review("Faltan el centro y el almacén de S/4HANA (Configuración › SAP).");

        var lines = ErpLines.For(record);
        if (_settings.ToSapQuantity(record.NetWeight) <= 0 || lines.Any(l => _settings.ToSapQuantity(l.Kg) <= 0))
            return ErpSendResult.Review("El peso neto es cero.");
        // En una carga mixta cada producto se registra en su posición: necesita su código de material.
        if (lines.Count > 1 && lines.FirstOrDefault(l => l.ErpCode is null) is { } missing)
            return ErpSendResult.Review($"Falta el código SAP del producto \"{missing.ProductName}\" (Catálogos): en una carga mixta cada producto lo necesita.");

        return record.MovementType switch
        {
            MovementType.Receipt => await SendReceiptAsync(record, lines, ct),
            MovementType.Dispatch => await SendDispatchAsync(record, lines, ct),
            _ => ErpSendResult.Review("El pesaje no indica si es recepción o despacho.")
        };
    }

    private string Unit => _settings.Unit == SapQuantityUnit.Tonnes ? "TO" : "KG";

    // ── Recepción ────────────────────────────────────────────

    private async Task<ErpSendResult> SendReceiptAsync(WeighingRecord record, IReadOnlyList<ErpLine> lines, CancellationToken ct)
    {
        var ticket = record.TicketNumber;
        var existing = await GetAsync(Query(MaterialDocumentPath + "A_MaterialDocumentHeader",
            "$select=MaterialDocument,MaterialDocumentYear&$filter=" + Uri.EscapeDataString($"MaterialDocumentHeaderText eq {ErpHttp.ODataString(ticket)}")), ct);
        if (Results(existing).FirstOrDefault() is JsonObject found)
            return ErpSendResult.Ok($"Documento de material {found["MaterialDocument"]}/{found["MaterialDocumentYear"]} (ya existía)");

        var reference = record.ErpDocumentRef?.Trim();
        var items = new JsonArray();
        foreach (var l in lines)
        {
            var material = l.ErpCode;
            var item = new JsonObject
            {
                ["Plant"] = _settings.Plant.Trim(),
                ["StorageLocation"] = _settings.StorageLocation.Trim(),
                ["QuantityInEntryUnit"] = _settings.ToSapQuantity(l.Kg).ToString("0.###", CultureInfo.InvariantCulture),
                ["EntryUnit"] = Unit
            };

            if (!string.IsNullOrEmpty(reference))
            {
                var (poItem, error) = await FindPurchaseOrderItemAsync(reference, material, ct);
                if (poItem is null) return ErpSendResult.Review(error!);
                item["GoodsMovementType"] = "101";
                item["PurchaseOrder"] = reference;
                item["PurchaseOrderItem"] = poItem.Value.Item;
                item["GoodsMovementRefDocType"] = "B";
                item["Material"] = poItem.Value.Material;
            }
            else
            {
                if (string.IsNullOrEmpty(material))
                    return ErpSendResult.Review($"Falta el código SAP del producto \"{l.ProductName}\" (Catálogos) o el número de orden de compra.");
                item["GoodsMovementType"] = "501";
                item["Material"] = material;
                if (record.Company?.ErpCode is { Length: > 0 } supplier) item["Supplier"] = supplier.Trim();
            }
            items.Add(item);
        }

        var date = ODataDate(record.WeighOutTime ?? record.WeighInTime);
        var body = new JsonObject
        {
            // 01 = entrada contra orden de compra; 05 = otras entradas (movimiento 501, sin orden).
            ["GoodsMovementCode"] = string.IsNullOrEmpty(reference) ? "05" : "01",
            ["PostingDate"] = date,
            ["DocumentDate"] = date,
            ["MaterialDocumentHeaderText"] = ticket.Length > 25 ? ticket[..25] : ticket,
            ["to_MaterialDocumentItem"] = new JsonObject { ["results"] = items }
        };
        if (!string.IsNullOrWhiteSpace(record.DispatchGuide))
            body["ReferenceDocument"] = record.DispatchGuide.Trim() is { Length: > 16 } g ? g[..16] : record.DispatchGuide.Trim();

        var created = await PostAsync(Query(MaterialDocumentPath + "A_MaterialDocumentHeader"), body, ifMatch: null, ct);
        var d = created["d"] ?? created;
        return ErpSendResult.Ok($"Documento de material {d["MaterialDocument"]}/{d["MaterialDocumentYear"]}");
    }

    private async Task<((string Item, string Material)?, string?)> FindPurchaseOrderItemAsync(string po, string? material, CancellationToken ct)
    {
        var json = await GetAsync(Query(PurchaseOrderPath + "A_PurchaseOrderItem",
            "$select=PurchaseOrderItem,Material,IsCompletelyDelivered&$filter=" + Uri.EscapeDataString($"PurchaseOrder eq {ErpHttp.ODataString(po)}")), ct);
        var open = Results(json).OfType<JsonObject>()
            .Where(i => i["IsCompletelyDelivered"]?.GetValue<bool>() != true)
            .ToList();
        if (open.Count == 0) return (null, $"La orden de compra {po} no existe o no tiene posiciones abiertas en S/4HANA.");

        var matches = string.IsNullOrEmpty(material)
            ? open
            : open.Where(i => string.Equals(i["Material"]?.GetValue<string>()?.TrimStart('0'), material.TrimStart('0'), StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) return (null, $"La orden de compra {po} no tiene una posición abierta del material {material}.");
        if (matches.Count > 1 && string.IsNullOrEmpty(material))
            return (null, $"La orden de compra {po} tiene varias posiciones: indique el código SAP del producto en Catálogos.");
        return ((matches[0]["PurchaseOrderItem"]!.GetValue<string>(), matches[0]["Material"]!.GetValue<string>()), null);
    }

    // ── Despacho ─────────────────────────────────────────────

    private async Task<ErpSendResult> SendDispatchAsync(WeighingRecord record, IReadOnlyList<ErpLine> lines, CancellationToken ct)
    {
        var delivery = record.ErpDocumentRef?.Trim();
        if (string.IsNullOrEmpty(delivery))
            return ErpSendResult.Review("En S/4HANA el despacho necesita el número de la entrega de salida (campo «N° entrega SAP» en Pesaje).");

        var key = $"DeliveryDocument={ErpHttp.ODataString(delivery)}";
        var (header, headerTag) = await GetWithETagAsync(Query(DeliveryPath + $"A_OutbDeliveryHeader({key})",
            "$select=DeliveryDocument,OverallGoodsMovementStatus"), ct);
        if (header is null) return ErpSendResult.Review($"No existe la entrega {delivery} en S/4HANA.");
        var h = header["d"] ?? header;
        if (h["OverallGoodsMovementStatus"]?.GetValue<string>() == "C")
            return ErpSendResult.Ok($"Salida de mercancía de la entrega {delivery} (ya estaba contabilizada)");

        var items = Results(await GetAsync(Query(DeliveryPath + $"A_OutbDeliveryHeader({key})/to_DeliveryDocumentItem",
            "$select=DeliveryDocumentItem,Material"), ct)).OfType<JsonObject>().ToList();
        // Cantidad real pesada en la posición de cada producto y luego contabilizar la salida de mercancía.
        // Primero se buscan todas las posiciones: si falta alguna no se toca la entrega.
        var targets = new List<(string ItemNo, decimal Quantity)>();
        foreach (var l in lines)
        {
            var material = l.ErpCode;
            var matches = string.IsNullOrEmpty(material)
                ? items
                : items.Where(i => string.Equals(i["Material"]?.GetValue<string>()?.TrimStart('0'), material.TrimStart('0'), StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1)
                return ErpSendResult.Review(matches.Count == 0
                    ? $"La entrega {delivery} no tiene una posición del material {material}."
                    : $"La entrega {delivery} tiene varias posiciones: indique el código SAP del producto en Catálogos.");
            targets.Add((matches[0]["DeliveryDocumentItem"]!.GetValue<string>(), _settings.ToSapQuantity(l.Kg)));
        }

        foreach (var (itemNo, quantity) in targets)
        {
            var itemPath = DeliveryPath + $"A_OutbDeliveryItem(DeliveryDocument={ErpHttp.ODataString(delivery)},DeliveryDocumentItem={ErpHttp.ODataString(itemNo)})";
            var (_, itemTag) = await GetWithETagAsync(Query(itemPath, "$select=DeliveryDocumentItem"), ct);
            await SendAsync(HttpMethod.Patch, Query(itemPath), new JsonObject
            {
                ["ActualDeliveryQuantity"] = quantity.ToString("0.###", CultureInfo.InvariantCulture),
                ["DeliveryQuantityUnit"] = Unit
            }, itemTag ?? "*", ct);
        }

        var (_, freshHeaderTag) = await GetWithETagAsync(Query(DeliveryPath + $"A_OutbDeliveryHeader({key})", "$select=DeliveryDocument"), ct);
        await SendAsync(HttpMethod.Post, Query(DeliveryPath + "PostGoodsIssue", "DeliveryDocument=" + Uri.EscapeDataString(ErpHttp.ODataString(delivery))),
            null, freshHeaderTag ?? headerTag ?? "*", ct);

        return ErpSendResult.Ok($"Salida de mercancía de la entrega {delivery}");
    }

    // ── HTTP ─────────────────────────────────────────────────

    private async Task FetchCsrfTokenAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Query(MaterialDocumentPath));
        request.Headers.Add("x-csrf-token", "Fetch");
        using var response = await _http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new ErpException("S/4HANA rechazó el usuario o la contraseña.", transient: true);
        if (!response.IsSuccessStatusCode)
            throw new ErpException($"S/4HANA respondió {(int)response.StatusCode}: {await ReadErrorAsync(response, ct)}", ErpHttp.IsTransient(response.StatusCode));
        _csrfToken = response.Headers.TryGetValues("x-csrf-token", out var values) ? values.FirstOrDefault() : null;
    }

    private async Task<JsonNode> GetAsync(string path, CancellationToken ct)
    {
        var (json, _) = await GetWithETagAsync(path, ct);
        return json ?? throw new ErpException("S/4HANA no encontró el recurso pedido.", transient: false);
    }

    private async Task<(JsonNode? Json, string? ETag)> GetWithETagAsync(string path, CancellationToken ct)
    {
        using var response = await _http.GetAsync(path, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return (null, null);
        var json = await ReadJsonAsync(response, ct);
        var tag = response.Headers.ETag?.ToString() ?? (json["d"]?["__metadata"]?["etag"]?.GetValue<string>());
        return (json, tag);
    }

    private Task<JsonNode> PostAsync(string path, JsonObject body, string? ifMatch, CancellationToken ct)
        => SendAsync(HttpMethod.Post, path, body, ifMatch, ct);

    // Las escrituras llevan el token CSRF; si venció (403 "CSRF token validation failed") se pide otro y se repite una vez.
    private async Task<JsonNode> SendAsync(HttpMethod method, string path, JsonObject? body, string? ifMatch, CancellationToken ct)
    {
        if (_csrfToken is null) await FetchCsrfTokenAsync(ct);
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            if (_csrfToken is not null) request.Headers.Add("x-csrf-token", _csrfToken);
            if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);

            using var response = await _http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Forbidden && attempt == 0
                && response.Headers.TryGetValues("x-csrf-token", out var v) && v.Any(x => x.Equals("Required", StringComparison.OrdinalIgnoreCase)))
            {
                await FetchCsrfTokenAsync(ct);
                continue;
            }
            return await ReadJsonAsync(response, ct);
        }
    }

    private static async Task<JsonNode> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            var message = await ReadErrorAsync(response, ct);
            throw new ErpException($"S/4HANA respondió {(int)response.StatusCode}: {message}", ErpHttp.IsTransient(response.StatusCode));
        }
        var text = await response.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text) ?? new JsonObject();
    }

    /// <summary>Error OData v2: error.message.value, con el detalle de innererror si lo hay.</summary>
    internal static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        try
        {
            var error = JsonNode.Parse(text)?["error"];
            var value = error?["message"] is JsonObject m ? m["value"]?.GetValue<string>() : error?["message"]?.GetValue<string>();
            var details = (error?["innererror"]?["errordetails"] as JsonArray)?
                .Select(d => d?["message"]?.GetValue<string>()).Where(s => !string.IsNullOrWhiteSpace(s) && s != value).Distinct().ToList();
            if (!string.IsNullOrWhiteSpace(value))
                return details is { Count: > 0 } ? $"{value} ({string.Join("; ", details)})" : value;
        }
        catch (System.Text.Json.JsonException) { }
        catch (InvalidOperationException) { }
        return string.IsNullOrWhiteSpace(text) ? response.ReasonPhrase ?? "sin detalle" : text.Length > 300 ? text[..300] : text;
    }

    private static IEnumerable<JsonNode?> Results(JsonNode json)
        => json["d"]?["results"] as JsonArray ?? json["value"] as JsonArray ?? [];

    /// <summary>Fecha OData v2 (/Date(ms)/) del día local, a medianoche UTC como espera SAP.</summary>
    internal static string ODataDate(DateTime local)
    {
        var ms = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        return $"/Date({ms})/";
    }

    public ValueTask DisposeAsync()
    {
        _http.Dispose();
        return ValueTask.CompletedTask;
    }
}
