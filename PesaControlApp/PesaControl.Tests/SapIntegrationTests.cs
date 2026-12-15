using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PesaControl.Core.Licensing;
using PesaControl.Core.Models;
using PesaControl.Data.Data;
using PesaControl.Data.Services.Erp;

namespace PesaControl.Tests;

/// <summary>Módulo SAP: clave de activación por equipo, cola de envíos y conector de Business One.</summary>
public class SapIntegrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pesacontrol-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseService _db;

    public SapIntegrationTests() => _db = new DatabaseService(Path.Combine(_dir, "test.db"));

    // ── Activación ───────────────────────────────────────────

    private static (LicenseVerifier Verifier, ECDsa Key) NewVendorKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (new LicenseVerifier(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())), key);
    }

    private static readonly DateOnly Today = new(2026, 12, 15);

    [Fact]
    public void Activation_key_is_valid_only_for_its_machine_module_and_dates()
    {
        var (verifier, key) = NewVendorKey();
        var machine = MachineIdentity.FromRawId("4c4c4544-0042-4410-8051-b4c04f4e3232");
        var code = LicenseVerifier.Sign(new ModuleLicense
        {
            Module = PaidModules.Sap, MachineCode = machine, Customer = "Áridos del Sur", IssuedOn = Today,
            ExpiresOn = new DateOnly(2027, 12, 31)
        }, key);

        Assert.Equal(LicenseState.Valid, verifier.Check(code, PaidModules.Sap, machine, Today).State);
        // Pegado desde un correo, con saltos de línea y el código del equipo en minúsculas.
        var wrapped = code[..30] + "\r\n  " + code[30..];
        Assert.Equal(LicenseState.Valid, verifier.Check(wrapped, PaidModules.Sap, machine.ToLowerInvariant().Replace("-", ""), Today).State);

        Assert.Equal(LicenseState.OtherMachine, verifier.Check(code, PaidModules.Sap, MachineIdentity.FromRawId("otro"), Today).State);
        Assert.Equal(LicenseState.OtherModule, verifier.Check(code, "otro", machine, Today).State);
        Assert.Equal(LicenseState.Expired, verifier.Check(code, PaidModules.Sap, machine, new DateOnly(2028, 1, 1)).State);
        Assert.Equal(LicenseState.Missing, verifier.Check("  ", PaidModules.Sap, machine, Today).State);
    }

    [Fact]
    public void Tampered_or_foreign_keys_are_rejected()
    {
        var (verifier, key) = NewVendorKey();
        var machine = MachineIdentity.FromRawId("equipo");
        var license = new ModuleLicense { Module = PaidModules.Sap, MachineCode = machine, Customer = "Cliente", IssuedOn = Today };
        var code = LicenseVerifier.Sign(license, key);

        // Cambiar el cliente (o el equipo) en los datos rompe la firma.
        var parts = code[LicenseVerifier.Prefix.Length..].Split('.');
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(parts[0].Replace('-', '+').Replace('_', '/').PadRight((parts[0].Length + 3) / 4 * 4, '=')));
        var forged = Convert.ToBase64String(Encoding.UTF8.GetBytes(json.Replace("Cliente", "Otro"))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(LicenseState.Invalid, verifier.Check($"{LicenseVerifier.Prefix}{forged}.{parts[1]}", PaidModules.Sap, machine, Today).State);

        // Firmada por otra clave privada.
        var (_, otherKey) = NewVendorKey();
        Assert.Equal(LicenseState.Invalid, verifier.Check(LicenseVerifier.Sign(license, otherKey), PaidModules.Sap, machine, Today).State);
        Assert.Equal(LicenseState.Invalid, verifier.Check("PC1.basura", PaidModules.Sap, machine, Today).State);
    }

    [Fact]
    public void Machine_code_is_stable_and_formatted()
    {
        var a = MachineIdentity.FromRawId("4c4c4544-0042-4410-8051-b4c04f4e3232");
        Assert.Equal(a, MachineIdentity.FromRawId(" 4C4C4544-0042-4410-8051-B4C04F4E3232 "));
        Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}$", a);
        Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}$", MachineIdentity.Current);
    }

    // ── Configuración ────────────────────────────────────────

    [Fact]
    public async Task Sap_settings_round_trip()
    {
        await _db.InitializeAsync();
        var settings = new SapSettings
        {
            Enabled = true, Edition = SapEdition.S4Hana, ServiceUrl = "https://s4.example.cl", Client = "100",
            UserName = "PESAJE", Password = "Secreta#2026", Plant = "1000", StorageLocation = "0001",
            Unit = SapQuantityUnit.Tonnes, SendDispatches = false
        };
        await _db.SaveSapSettingsAsync(settings);

        var loaded = await _db.GetSapSettingsAsync();
        Assert.True(loaded.Enabled);
        Assert.Equal(SapEdition.S4Hana, loaded.Edition);
        Assert.Equal("Secreta#2026", loaded.Password);
        Assert.Equal("0001", loaded.StorageLocation);
        Assert.Equal(SapQuantityUnit.Tonnes, loaded.Unit);
        Assert.False(loaded.SendDispatches);
        Assert.Equal(24.24m, loaded.ToSapQuantity(24240m));
    }

    // ── Cola de envíos ───────────────────────────────────────

    private async Task<int> AddWeighingAsync(MovementType type, string? orderRef = null, string? productCode = "MAT-1",
        string? companyCode = "P0042", WeighingStatus status = WeighingStatus.Completed, string ticket = "P01-2026-12-0001")
    {
        await using var ctx = _db.CreateContext();
        var product = new Product { Name = "Ripio 3/4", ErpCode = productCode };
        var company = new Company { Name = "Áridos del Sur", RUT = "76.123.456-7", ErpCode = companyCode };
        var record = new WeighingRecord
        {
            TicketNumber = ticket, StationCode = "P01", LicensePlate = "ABCD12",
            WeighInTime = new DateTime(2026, 12, 15, 10, 2, 0), WeighOutTime = new DateTime(2026, 12, 15, 10, 41, 0),
            GrossWeight = 38450, TareWeight = 14210, NetWeight = 24240, Status = status,
            MovementType = type, ErpDocumentRef = orderRef, Product = product, Company = company
        };
        ctx.WeighingRecords.Add(record);
        await ctx.SaveChangesAsync();
        return record.Id;
    }

    private sealed class FakeConnector(Func<WeighingRecord, ErpSendResult> send) : IErpConnector
    {
        public int Calls;
        public string Target => "sap-b1";
        public Task<ErpSendResult> SendAsync(WeighingRecord record, CancellationToken ct) { Calls++; return Task.FromResult(send(record)); }
        public Task<string> TestConnectionAsync(CancellationToken ct) => Task.FromResult("ok");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Completed_weighings_are_queued_once_and_sent()
    {
        await _db.InitializeAsync();
        var settings = new SapSettings { Enabled = true };
        var outbox = new ErpOutboxService(_db);

        var receipt = await AddWeighingAsync(MovementType.Receipt);
        var none = await AddWeighingAsync(MovementType.None, ticket: "P01-2026-12-0002");
        var open = await AddWeighingAsync(MovementType.Receipt, status: WeighingStatus.WeighingIn, ticket: "P01-2026-12-0003");

        Assert.True(await outbox.EnqueueCompletedAsync(receipt, settings));
        Assert.False(await outbox.EnqueueCompletedAsync(receipt, settings)); // ya en cola
        Assert.False(await outbox.EnqueueCompletedAsync(none, settings));    // sin tipo de movimiento
        Assert.False(await outbox.EnqueueCompletedAsync(open, settings));    // sin salida

        var connector = new FakeConnector(r => ErpSendResult.Ok($"Entrada de mercancías N° 77 ({r.Product!.ErpCode})"));
        var result = await outbox.ProcessDueAsync(connector, CancellationToken.None);

        Assert.Equal(1, result.Sent);
        var exports = await outbox.GetRecentAsync();
        var sent = Assert.Single(exports);
        Assert.Equal(ErpExportStatus.Sent, sent.Status);
        Assert.Equal("Entrada de mercancías N° 77 (MAT-1)", sent.ExternalDocument);

        // Nada más que enviar.
        Assert.Equal(0, (await outbox.ProcessDueAsync(connector, CancellationToken.None)).Total);
    }

    [Fact]
    public async Task Transient_failures_back_off_and_data_errors_go_to_review()
    {
        await _db.InitializeAsync();
        var settings = new SapSettings { Enabled = true };
        var now = new DateTime(2026, 12, 15, 11, 0, 0);
        var outbox = new ErpOutboxService(_db, () => now);

        var a = await AddWeighingAsync(MovementType.Receipt);
        var b = await AddWeighingAsync(MovementType.Dispatch, ticket: "P01-2026-12-0002");
        await outbox.EnqueueCompletedAsync(a, settings);
        await outbox.EnqueueCompletedAsync(b, settings);

        // Servidor caído: falla el primero y no se insiste con el resto en esta pasada.
        var down = new FakeConnector(_ => ErpSendResult.Retry("No se pudo conectar"));
        var first = await outbox.ProcessDueAsync(down, CancellationToken.None);
        Assert.Equal(1, first.Failed);
        Assert.Equal(1, down.Calls);

        // Antes del minuto de espera el fallido no se reintenta; el otro sí sale.
        now = now.AddSeconds(30);
        var review = new FakeConnector(_ => ErpSendResult.Review("No existe la orden de compra N° 9 en SAP."));
        await outbox.ProcessDueAsync(review, CancellationToken.None);
        Assert.Equal(1, review.Calls);

        var summary = await outbox.GetSummaryAsync();
        Assert.Equal(1, summary.Failed);
        Assert.Equal(1, summary.NeedsReview);

        // Tras corregir el dato, "Reintentar" lo vuelve a poner en cola para ya.
        var inReview = (await outbox.GetRecentAsync()).Single(e => e.Status == ErpExportStatus.NeedsReview);
        await outbox.RetryAsync(inReview.Id);
        var ok = new FakeConnector(_ => ErpSendResult.Ok("Entrega N° 5"));
        now = now.AddMinutes(2);
        var again = await outbox.ProcessDueAsync(ok, CancellationToken.None);
        Assert.Equal(2, again.Sent);
    }

    [Fact]
    public async Task Cancelling_after_sending_leaves_a_review_notice()
    {
        await _db.InitializeAsync();
        var settings = new SapSettings { Enabled = true };
        var outbox = new ErpOutboxService(_db);
        var id = await AddWeighingAsync(MovementType.Receipt);
        await outbox.EnqueueCompletedAsync(id, settings);
        await outbox.ProcessDueAsync(new FakeConnector(_ => ErpSendResult.Ok("Entrada de mercancías N° 12")), CancellationToken.None);

        await outbox.OnCancelledAsync(id);

        var notice = (await outbox.GetRecentAsync()).Single(e => e.Event == ErpEvent.Cancelled);
        Assert.Equal(ErpExportStatus.NeedsReview, notice.Status);
        Assert.Contains("Entrada de mercancías N° 12", notice.LastError);
    }

    // ── SAP Business One (Service Layer simulado) ─────────────

    private sealed class FakeServiceLayer : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Path, string Body)> Requests = [];
        public string? ExistingDeliveryNote;
        public JsonObject? PurchaseOrder;
        public bool ExpireSessionOnce;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.Method, path, body));

            if (path.EndsWith("/Login")) return Json(HttpStatusCode.OK, """{"SessionId":"abc","SessionTimeout":30}""");
            if (ExpireSessionOnce && !path.EndsWith("/Login"))
            {
                ExpireSessionOnce = false;
                return Json(HttpStatusCode.Unauthorized, """{"error":{"code":301,"message":{"lang":"en-us","value":"Invalid session."}}}""");
            }
            if (request.Method == HttpMethod.Get && path.Contains("/PurchaseDeliveryNotes?"))
                return Json(HttpStatusCode.OK, ExistingDeliveryNote is null ? """{"value":[]}""" : $$"""{"value":[{"DocEntry":5,"DocNum":{{ExistingDeliveryNote}}}]}""");
            if (request.Method == HttpMethod.Get && path.Contains("/PurchaseOrders?"))
                return Json(HttpStatusCode.OK, new JsonObject { ["value"] = PurchaseOrder is null ? new JsonArray() : new JsonArray(JsonNode.Parse(PurchaseOrder.ToJsonString())) }.ToJsonString());
            if (request.Method == HttpMethod.Post && path.EndsWith("/PurchaseDeliveryNotes"))
                return Json(HttpStatusCode.Created, """{"DocEntry":901,"DocNum":4512}""");
            return Json(HttpStatusCode.NotFound, """{"error":{"code":-1,"message":{"lang":"en-us","value":"Not found"}}}""");
        }

        private static HttpResponseMessage Json(HttpStatusCode code, string json)
            => new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static SapSettings B1Settings => new()
    {
        Enabled = true, ServiceUrl = "https://sap-b1:50000", CompanyDb = "SBO_ARIDOS", UserName = "manager", Password = "x",
        Unit = SapQuantityUnit.Tonnes
    };

    private async Task<WeighingRecord> LoadAsync(int id)
    {
        await using var ctx = _db.CreateContext();
        return await ctx.WeighingRecords.Include(r => r.Product).Include(r => r.Company).SingleAsync(r => r.Id == id);
    }

    [Fact]
    public async Task B1_receipt_against_purchase_order_uses_the_matching_open_line()
    {
        await _db.InitializeAsync();
        var record = await LoadAsync(await AddWeighingAsync(MovementType.Receipt, orderRef: "1050"));
        var sl = new FakeServiceLayer
        {
            PurchaseOrder = JsonNode.Parse("""
                {"DocEntry":330,"DocNum":1050,"CardCode":"P0042","DocumentStatus":"bost_Open","DocumentLines":[
                  {"LineNum":0,"ItemCode":"MAT-9","LineStatus":"bost_Open"},
                  {"LineNum":1,"ItemCode":"MAT-1","LineStatus":"bost_Open"}]}
                """)!.AsObject(),
            ExpireSessionOnce = false
        };
        await using var connector = new SapB1Connector(B1Settings, sl);

        var result = await connector.SendAsync(record, CancellationToken.None);

        Assert.Equal(ErpSendOutcome.Sent, result.Outcome);
        Assert.Equal("Entrada de mercancías N° 4512", result.Document);
        var post = sl.Requests.Single(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/PurchaseDeliveryNotes"));
        Assert.StartsWith("/b1s/v1/", post.Path);
        var body = JsonNode.Parse(post.Body)!;
        Assert.Equal("P0042", body["CardCode"]!.GetValue<string>());
        Assert.Equal("P01-2026-12-0001", body["NumAtCard"]!.GetValue<string>());
        var line = body["DocumentLines"]![0]!;
        Assert.Equal(22, line["BaseType"]!.GetValue<int>());
        Assert.Equal(330, line["BaseEntry"]!.GetValue<int>());
        Assert.Equal(1, line["BaseLine"]!.GetValue<int>());
        Assert.Equal(24.24m, line["Quantity"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task B1_does_not_duplicate_a_document_that_already_exists()
    {
        await _db.InitializeAsync();
        var record = await LoadAsync(await AddWeighingAsync(MovementType.Receipt));
        var sl = new FakeServiceLayer { ExistingDeliveryNote = "4400", ExpireSessionOnce = true };
        await using var connector = new SapB1Connector(B1Settings, sl);

        var result = await connector.SendAsync(record, CancellationToken.None);

        Assert.Equal(ErpSendOutcome.Sent, result.Outcome);
        Assert.Contains("4400", result.Document);
        Assert.DoesNotContain(sl.Requests, r => r.Method == HttpMethod.Post && r.Path.EndsWith("/PurchaseDeliveryNotes"));
        // La sesión vencida se renovó sola.
        Assert.Equal(2, sl.Requests.Count(r => r.Path.EndsWith("/Login")));
    }

    [Fact]
    public async Task B1_reports_missing_codes_and_closed_orders_for_review()
    {
        await _db.InitializeAsync();
        var noCodes = await LoadAsync(await AddWeighingAsync(MovementType.Receipt, companyCode: null));
        await using (var connector = new SapB1Connector(B1Settings, new FakeServiceLayer()))
        {
            var result = await connector.SendAsync(noCodes, CancellationToken.None);
            Assert.Equal(ErpSendOutcome.NeedsReview, result.Outcome);
            Assert.Contains("código SAP de la empresa", result.Error);
        }

        var closed = await LoadAsync(await AddWeighingAsync(MovementType.Receipt, orderRef: "77", ticket: "P01-2026-12-0002"));
        var sl = new FakeServiceLayer
        {
            PurchaseOrder = JsonNode.Parse("""{"DocEntry":1,"DocNum":77,"CardCode":"P1","DocumentStatus":"bost_Close","DocumentLines":[]}""")!.AsObject()
        };
        await using (var connector = new SapB1Connector(B1Settings, sl))
        {
            var result = await connector.SendAsync(closed, CancellationToken.None);
            Assert.Equal(ErpSendOutcome.NeedsReview, result.Outcome);
            Assert.Contains("cerrada", result.Error);
        }
    }

    // ── SAP S/4HANA (OData simulado) ──────────────────────────

    private sealed class FakeS4 : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Path, string Body, string? Csrf, string? IfMatch)> Requests = [];
        public bool ExistingMaterialDocument;
        public string GoodsMovementStatus = "A";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            request.Headers.TryGetValues("x-csrf-token", out var csrf);
            request.Headers.TryGetValues("If-Match", out var ifMatch);
            Requests.Add((request.Method, path, body, csrf?.FirstOrDefault(), ifMatch?.FirstOrDefault()));

            HttpResponseMessage Json(HttpStatusCode code, string json, string? etag = null)
            {
                var r = new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                if (etag is not null) r.Headers.TryAddWithoutValidation("ETag", etag);
                return r;
            }

            if (csrf?.FirstOrDefault() == "Fetch")
            {
                var r = Json(HttpStatusCode.OK, "{}");
                r.Headers.Add("x-csrf-token", "tok123");
                return r;
            }
            if (request.Method == HttpMethod.Get && path.Contains("A_MaterialDocumentHeader?"))
                return Json(HttpStatusCode.OK, ExistingMaterialDocument
                    ? """{"d":{"results":[{"MaterialDocument":"4900000001","MaterialDocumentYear":"2026"}]}}"""
                    : """{"d":{"results":[]}}""");
            if (request.Method == HttpMethod.Get && path.Contains("A_PurchaseOrderItem?"))
                return Json(HttpStatusCode.OK, """{"d":{"results":[{"PurchaseOrderItem":"10","Material":"MAT-9","IsCompletelyDelivered":false},{"PurchaseOrderItem":"20","Material":"MAT-1","IsCompletelyDelivered":false}]}}""");
            if (request.Method == HttpMethod.Post && path.Contains("A_MaterialDocumentHeader"))
                return Json(HttpStatusCode.Created, """{"d":{"MaterialDocument":"4900000077","MaterialDocumentYear":"2026"}}""");
            if (request.Method == HttpMethod.Get && path.Contains("/to_DeliveryDocumentItem"))
                return Json(HttpStatusCode.OK, """{"d":{"results":[{"DeliveryDocumentItem":"10","Material":"MAT-1"}]}}""");
            if (request.Method == HttpMethod.Get && path.Contains("A_OutbDeliveryItem("))
                return Json(HttpStatusCode.OK, """{"d":{"DeliveryDocumentItem":"10"}}""", "W/\"item-1\"");
            if (request.Method == HttpMethod.Get && path.Contains("A_OutbDeliveryHeader("))
                return Json(HttpStatusCode.OK, "{\"d\":{\"DeliveryDocument\":\"80000001\",\"OverallGoodsMovementStatus\":\"" + GoodsMovementStatus + "\"}}", "W/\"head-1\"");
            if (request.Method == HttpMethod.Patch || (request.Method == HttpMethod.Post && path.Contains("PostGoodsIssue")))
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            return Json(HttpStatusCode.NotFound, """{"error":{"code":"X","message":{"lang":"es","value":"No encontrado"}}}""");
        }
    }

    private static SapSettings S4Settings => new()
    {
        Enabled = true, Edition = SapEdition.S4Hana, ServiceUrl = "https://s4.example.cl/sap/opu/odata/sap/", Client = "100",
        UserName = "PESAJE", Password = "x", Plant = "1000", StorageLocation = "0001", Unit = SapQuantityUnit.Tonnes
    };

    [Fact]
    public async Task S4_receipt_against_purchase_order_posts_movement_101()
    {
        await _db.InitializeAsync();
        var record = await LoadAsync(await AddWeighingAsync(MovementType.Receipt, orderRef: "4500000123"));
        var s4 = new FakeS4();
        await using var connector = new SapS4Connector(S4Settings, s4);

        var result = await connector.SendAsync(record, CancellationToken.None);

        Assert.Equal(ErpSendOutcome.Sent, result.Outcome);
        Assert.Equal("Documento de material 4900000077/2026", result.Document);
        var post = s4.Requests.Single(r => r.Method == HttpMethod.Post);
        Assert.StartsWith("/sap/opu/odata/sap/API_MATERIAL_DOCUMENT_SRV/A_MaterialDocumentHeader?sap-client=100", post.Path);
        Assert.Equal("tok123", post.Csrf);
        var body = JsonNode.Parse(post.Body)!;
        Assert.Equal("01", body["GoodsMovementCode"]!.GetValue<string>());
        Assert.Equal("P01-2026-12-0001", body["MaterialDocumentHeaderText"]!.GetValue<string>());
        Assert.Matches(@"^/Date\(\d+\)/$", body["PostingDate"]!.GetValue<string>());
        var item = body["to_MaterialDocumentItem"]!["results"]![0]!;
        Assert.Equal("101", item["GoodsMovementType"]!.GetValue<string>());
        Assert.Equal("20", item["PurchaseOrderItem"]!.GetValue<string>());
        Assert.Equal("24.24", item["QuantityInEntryUnit"]!.GetValue<string>());
        Assert.Equal("TO", item["EntryUnit"]!.GetValue<string>());
    }

    [Fact]
    public async Task S4_receipt_is_not_duplicated_and_without_order_uses_501()
    {
        await _db.InitializeAsync();
        var record = await LoadAsync(await AddWeighingAsync(MovementType.Receipt));

        var existing = new FakeS4 { ExistingMaterialDocument = true };
        await using (var connector = new SapS4Connector(S4Settings, existing))
        {
            var result = await connector.SendAsync(record, CancellationToken.None);
            Assert.Contains("ya existía", result.Document);
            Assert.DoesNotContain(existing.Requests, r => r.Method == HttpMethod.Post);
        }

        var fresh = new FakeS4();
        await using (var connector = new SapS4Connector(S4Settings, fresh))
        {
            await connector.SendAsync(record, CancellationToken.None);
            var body = JsonNode.Parse(fresh.Requests.Single(r => r.Method == HttpMethod.Post).Body)!;
            Assert.Equal("05", body["GoodsMovementCode"]!.GetValue<string>());
            var item = body["to_MaterialDocumentItem"]!["results"]![0]!;
            Assert.Equal("501", item["GoodsMovementType"]!.GetValue<string>());
            Assert.Equal("MAT-1", item["Material"]!.GetValue<string>());
            Assert.Equal("P0042", item["Supplier"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task S4_dispatch_sets_the_weighed_quantity_and_posts_goods_issue()
    {
        await _db.InitializeAsync();
        var noDelivery = await LoadAsync(await AddWeighingAsync(MovementType.Dispatch));
        await using (var connector = new SapS4Connector(S4Settings, new FakeS4()))
        {
            var result = await connector.SendAsync(noDelivery, CancellationToken.None);
            Assert.Equal(ErpSendOutcome.NeedsReview, result.Outcome);
            Assert.Contains("entrega", result.Error);
        }

        var record = await LoadAsync(await AddWeighingAsync(MovementType.Dispatch, orderRef: "80000001", ticket: "P01-2026-12-0002"));
        var s4 = new FakeS4();
        await using (var connector = new SapS4Connector(S4Settings, s4))
        {
            var result = await connector.SendAsync(record, CancellationToken.None);
            Assert.Equal(ErpSendOutcome.Sent, result.Outcome);
        }
        var patch = s4.Requests.Single(r => r.Method == HttpMethod.Patch);
        Assert.Contains("A_OutbDeliveryItem(DeliveryDocument='80000001',DeliveryDocumentItem='10')", patch.Path);
        Assert.Equal("W/\"item-1\"", patch.IfMatch);
        Assert.Equal("24.24", JsonNode.Parse(patch.Body)!["ActualDeliveryQuantity"]!.GetValue<string>());
        var pgi = s4.Requests.Single(r => r.Method == HttpMethod.Post && r.Path.Contains("PostGoodsIssue"));
        Assert.Contains("DeliveryDocument='80000001'", pgi.Path);
        Assert.Equal("W/\"head-1\"", pgi.IfMatch);

        // Si la salida ya estaba contabilizada, no se toca nada.
        var done = new FakeS4 { GoodsMovementStatus = "C" };
        await using (var connector = new SapS4Connector(S4Settings, done))
        {
            var result = await connector.SendAsync(record, CancellationToken.None);
            Assert.Contains("ya estaba", result.Document);
            Assert.DoesNotContain(done.Requests, r => r.Method == HttpMethod.Patch);
        }
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
