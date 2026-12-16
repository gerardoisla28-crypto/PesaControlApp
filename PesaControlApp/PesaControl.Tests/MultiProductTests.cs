using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PesaControl.Core.Models;
using PesaControl.Data.Data;
using PesaControl.Data.Repositories;
using PesaControl.Data.Services.Erp;

namespace PesaControl.Tests;

/// <summary>Módulo «Varios productos por pesaje»: reparto del neto, filtros, reportes y envío a SAP.</summary>
public class MultiProductTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pesacontrol-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseService _db;

    public MultiProductTests() => _db = new DatabaseService(Path.Combine(_dir, "test.db"));

    private static WeighingProductLine Line(int id, string name, decimal kg) => new() { ProductId = id, ProductName = name, Kg = kg };

    // ── Reparto del neto ─────────────────────────────────────

    [Fact]
    public void Last_line_takes_the_rest_of_the_net()
    {
        var split = ProductLines.Distribute([Line(1, "Arena", 10000), Line(2, "Ripio", 0)], netKg: 15240, decimals: 0);

        Assert.True(split.IsValid);
        Assert.Equal(10000, split.Lines[0].Kg);
        Assert.Equal(5240, split.Lines[1].Kg);
        Assert.Equal(15240, split.Lines.Sum(l => l.Kg));
    }

    [Fact]
    public void Declared_kilos_equal_to_or_above_the_net_are_rejected()
    {
        var split = ProductLines.Distribute([Line(1, "Arena", 10000), Line(2, "Gravilla", 6000), Line(3, "Ripio", 0)], netKg: 15000, decimals: 0);

        Assert.False(split.IsValid);
        Assert.Contains("Ripio", split.Error);
    }

    [Fact]
    public void Lines_need_two_products_kilos_and_no_repeats()
    {
        Assert.NotNull(ProductLines.Validate([Line(1, "Arena", 0)]));
        Assert.Contains("kilos", ProductLines.Validate([Line(1, "Arena", 0), Line(2, "Ripio", 0)]));
        Assert.Contains("producto de la línea 2", ProductLines.Validate([Line(1, "Arena", 100), new WeighingProductLine()]));
        Assert.Contains("repetido", ProductLines.Validate([Line(1, "Arena", 100), Line(1, "Arena", 0)]));
        Assert.Null(ProductLines.Validate([Line(1, "Arena", 100), Line(2, "Ripio", 0)]));
    }

    [Fact]
    public void Record_shows_summary_ticket_detail_and_breakdown()
    {
        var record = new WeighingRecord
        {
            NetWeight = 15000,
            ProductLinesJson = ProductLines.Serialize([Line(1, "Arena", 10000), Line(2, "Ripio", 5000)])
        };

        Assert.True(record.HasProductLines);
        Assert.Equal(2, record.ProductLineItems.Count);
        Assert.Contains("Arena", record.ProductText);
        Assert.Contains("Ripio", record.ProductText);
        Assert.Equal([10000m, 5000m], record.ProductBreakdown().Select(b => b.Kg));
        var ticket = ProductLines.TicketLines(record).ToList();
        Assert.Equal(4, ticket.Count);
        Assert.All(ticket.Skip(1).Take(2), l => Assert.Equal(32, l.Length));
        Assert.Contains("declarados", ticket[^1]);

        var single = new WeighingRecord { NetWeight = 8000, ProductId = 4, Product = new Product { Id = 4, Name = "Arena" } };
        Assert.Equal("Arena", single.ProductText);
        Assert.Empty(ProductLines.TicketLines(single));
        Assert.Equal(8000, single.ProductBreakdown().Single().Kg);
    }

    // ── Pesaje por etapas ────────────────────────────────────

    [Fact]
    public void Staged_weighing_measures_each_product_and_the_last_takes_the_final_pass()
    {
        // Despacho: entra vacío (tara 14.000), carga arena y se pesa (24.000), carga ripio y sale (29.500).
        const decimal tare = 14000, afterSand = 24000, gross = 29500;
        var lines = new List<WeighingProductLine> { Line(1, "Arena", 0), Line(2, "Ripio", 0) };

        Assert.Equal(tare, ProductLines.StageReference(lines, 0, tare));
        lines[0].Kg = ProductLines.StageKg(tare, afterSand);
        lines[0].ScaleKg = afterSand;
        Assert.Equal(afterSand, ProductLines.StageReference(lines, 1, tare));

        var split = ProductLines.Distribute(lines, gross - tare, decimals: 0);
        Assert.True(split.IsValid);
        Assert.Equal(10000, split.Lines[0].Kg);
        Assert.Equal(gross - afterSand, split.Lines[1].Kg);
        Assert.True(split.Lines[0].IsMeasured);

        var record = new WeighingRecord { NetWeight = gross - tare, ProductLinesJson = ProductLines.Serialize(split.Lines) };
        Assert.Equal(afterSand, record.ProductLineItems[0].ScaleKg);
        Assert.Contains("etapas", ProductLines.TicketLines(record).Last());
    }

    [Fact]
    public void Unloading_stages_also_count_and_stages_go_in_order()
    {
        // Recepción: entra cargado (30.000) y descarga el 1er producto (21.000).
        Assert.Equal(9000, ProductLines.StageKg(30000, 21000));

        var lines = new List<WeighingProductLine> { Line(1, "Arena", 5000), Line(2, "Gravilla", 0), Line(3, "Ripio", 0) };
        Assert.Null(ProductLines.StageReference(lines, 1, 30000)); // la 1ª se declaró a mano
    }

    // ── Base de datos: guardado y filtro por producto ────────

    [Fact]
    public async Task Filter_by_product_finds_mixed_loads_that_carry_it()
    {
        await _db.InitializeAsync();
        int arena, ripio, gravilla;
        await using (var ctx = _db.CreateContext())
        {
            var a = new Product { Name = "Arena" };
            var r = new Product { Name = "Ripio" };
            var g = new Product { Name = "Gravilla" };
            ctx.Products.AddRange(a, r, g);
            await ctx.SaveChangesAsync();
            (arena, ripio, gravilla) = (a.Id, r.Id, g.Id);

            ctx.WeighingRecords.Add(new WeighingRecord
            {
                TicketNumber = "T-1", StationCode = "P01", LicensePlate = "ABCD12", WeighInTime = DateTime.Now,
                Status = WeighingStatus.Completed, NetWeight = 15000, ProductId = arena,
                ProductLinesJson = ProductLines.Serialize([Line(arena, "Arena", 10000), Line(ripio, "Ripio", 5000)])
            });
            ctx.WeighingRecords.Add(new WeighingRecord
            {
                TicketNumber = "T-2", StationCode = "P01", LicensePlate = "EFGH34", WeighInTime = DateTime.Now,
                Status = WeighingStatus.Completed, NetWeight = 9000, ProductId = gravilla
            });
            await ctx.SaveChangesAsync();
        }

        await using var read = _db.CreateContext();
        var repo = new WeighingRepository(read);
        Assert.Equal(["T-1"], (await repo.GetPagedAsync(1, 50, null, null, null, null, null, ripio, null)).Items.Select(w => w.TicketNumber));
        Assert.Equal(["T-1"], (await repo.GetPagedAsync(1, 50, null, null, null, null, null, arena, null)).Items.Select(w => w.TicketNumber));
        Assert.Equal(["T-2"], (await repo.GetPagedAsync(1, 50, null, null, null, null, null, gravilla, null)).Items.Select(w => w.TicketNumber));
    }

    // ── SAP Business One ─────────────────────────────────────

    private sealed class FakeServiceLayer : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Path, string Body)> Requests = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.Method, path, body));

            if (path.EndsWith("/Login")) return Json(HttpStatusCode.OK, """{"SessionId":"abc","SessionTimeout":30}""");
            if (request.Method == HttpMethod.Get && path.Contains("/DeliveryNotes?")) return Json(HttpStatusCode.OK, """{"value":[]}""");
            if (request.Method == HttpMethod.Get && path.Contains("/Orders?"))
                return Json(HttpStatusCode.OK, """
                    {"value":[{"DocEntry":77,"DocNum":2001,"CardCode":"C0100","DocumentStatus":"bost_Open","DocumentLines":[
                      {"LineNum":0,"ItemCode":"ARE-01","LineStatus":"bost_Open"},
                      {"LineNum":1,"ItemCode":"RIP-34","LineStatus":"bost_Open"}]}]}
                    """);
            if (request.Method == HttpMethod.Post && path.EndsWith("/DeliveryNotes"))
                return Json(HttpStatusCode.Created, """{"DocEntry":902,"DocNum":7001}""");
            return Json(HttpStatusCode.NotFound, """{"error":{"code":-1,"message":{"lang":"en-us","value":"Not found"}}}""");
        }

        private static HttpResponseMessage Json(HttpStatusCode code, string json)
            => new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static SapSettings B1Settings => new()
    {
        Enabled = true, ServiceUrl = "https://sap-b1:50000", CompanyDb = "SBO_ARIDOS", UserName = "manager", Password = "x",
        Unit = SapQuantityUnit.Kilograms
    };

    private static WeighingRecord MixedDispatch(string? orderRef, string? ripioCode = "RIP-34")
    {
        var arena = new Product { Id = 1, Name = "Arena", ErpCode = "ARE-01" };
        var ripio = new Product { Id = 2, Name = "Ripio 3/4", ErpCode = ripioCode };
        return new WeighingRecord
        {
            TicketNumber = "P01-2026-12-0007", StationCode = "P01", LicensePlate = "ABCD12",
            WeighingType = WeighingType.Dispatch, MovementType = MovementType.Dispatch, ErpDocumentRef = orderRef,
            WeighInTime = new DateTime(2026, 12, 16, 9, 0, 0), WeighOutTime = new DateTime(2026, 12, 16, 9, 30, 0),
            GrossWeight = 14000, TareWeight = 29000, NetWeight = 15000, Status = WeighingStatus.Completed,
            ProductId = 1, Product = arena,
            Company = new Company { Name = "Constructora Norte", ErpCode = "C0100" },
            ProductLinesJson = ProductLines.Serialize([Line(1, "Arena", 10000), Line(2, "Ripio 3/4", 5000)]),
            LineProducts = new Dictionary<int, Product> { [1] = arena, [2] = ripio }
        };
    }

    [Fact]
    public async Task B1_sends_one_document_line_per_product()
    {
        var sl = new FakeServiceLayer();
        await using var connector = new SapB1Connector(B1Settings, sl);

        var result = await connector.SendAsync(MixedDispatch(orderRef: null), CancellationToken.None);

        Assert.Equal(ErpSendOutcome.Sent, result.Outcome);
        var body = JsonNode.Parse(sl.Requests.Single(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/DeliveryNotes")).Body)!;
        var lines = body["DocumentLines"]!.AsArray();
        Assert.Equal(2, lines.Count);
        Assert.Equal("ARE-01", lines[0]!["ItemCode"]!.GetValue<string>());
        Assert.Equal(10000m, lines[0]!["Quantity"]!.GetValue<decimal>());
        Assert.Equal("RIP-34", lines[1]!["ItemCode"]!.GetValue<string>());
        Assert.Equal(5000m, lines[1]!["Quantity"]!.GetValue<decimal>());
        Assert.Contains("carga mixta", body["Comments"]!.GetValue<string>());
    }

    [Fact]
    public async Task B1_against_an_order_uses_each_products_open_line()
    {
        var sl = new FakeServiceLayer();
        await using var connector = new SapB1Connector(B1Settings, sl);

        var result = await connector.SendAsync(MixedDispatch(orderRef: "2001"), CancellationToken.None);

        Assert.Equal(ErpSendOutcome.Sent, result.Outcome);
        var body = JsonNode.Parse(sl.Requests.Single(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/DeliveryNotes")).Body)!;
        var lines = body["DocumentLines"]!.AsArray();
        Assert.Equal([0, 1], lines.Select(l => l!["BaseLine"]!.GetValue<int>()));
        Assert.Equal("C0100", body["CardCode"]!.GetValue<string>());
    }

    [Fact]
    public async Task B1_asks_for_review_when_a_mixed_product_has_no_sap_code()
    {
        await using var connector = new SapB1Connector(B1Settings, new FakeServiceLayer());

        var result = await connector.SendAsync(MixedDispatch(orderRef: "2001", ripioCode: null), CancellationToken.None);

        Assert.Equal(ErpSendOutcome.NeedsReview, result.Outcome);
        Assert.Contains("Ripio 3/4", result.Error);
    }

    [Fact]
    public async Task Outbox_loads_the_products_of_each_line_before_sending()
    {
        await _db.InitializeAsync();
        int id;
        await using (var ctx = _db.CreateContext())
        {
            var arena = new Product { Name = "Arena", ErpCode = "ARE-01" };
            var ripio = new Product { Name = "Ripio", ErpCode = "RIP-34" };
            ctx.Products.AddRange(arena, ripio);
            await ctx.SaveChangesAsync();
            var record = new WeighingRecord
            {
                TicketNumber = "P01-2026-12-0009", StationCode = "P01", LicensePlate = "ABCD12",
                WeighInTime = DateTime.Now, WeighOutTime = DateTime.Now, NetWeight = 15000, Status = WeighingStatus.Completed,
                WeighingType = WeighingType.Dispatch, MovementType = MovementType.Dispatch, ProductId = arena.Id,
                ProductLinesJson = ProductLines.Serialize([Line(arena.Id, "Arena", 10000), Line(ripio.Id, "Ripio", 5000)])
            };
            ctx.WeighingRecords.Add(record);
            await ctx.SaveChangesAsync();
            id = record.Id;
        }

        var outbox = new ErpOutboxService(_db);
        Assert.True(await outbox.EnqueueCompletedAsync(id, new SapSettings { Enabled = true }));
        IReadOnlyList<ErpLine>? seen = null;
        await outbox.ProcessDueAsync(new CapturingConnector(r => seen = ErpLines.For(r)), CancellationToken.None);

        Assert.NotNull(seen);
        Assert.Equal(["ARE-01", "RIP-34"], seen!.Select(l => l.ErpCode));
        Assert.Equal([10000m, 5000m], seen!.Select(l => l.Kg));
    }

    private sealed class CapturingConnector(Action<WeighingRecord> capture) : IErpConnector
    {
        public string Target => "sap-b1";
        public Task<ErpSendResult> SendAsync(WeighingRecord record, CancellationToken ct) { capture(record); return Task.FromResult(ErpSendResult.Ok("doc")); }
        public Task<string> TestConnectionAsync(CancellationToken ct) => Task.FromResult("ok");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
