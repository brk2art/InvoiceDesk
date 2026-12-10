using System.Text.Json;
using InvoiceDesk.Ai;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

var builder = Host.CreateApplicationBuilder(args);

// stdout carries the MCP messages, so all logging goes to stderr
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

// Usage: dotnet run -- --samples C:\path\to\samples   (the client starts us from its own folder)
string samples = builder.Configuration["samples"] ?? "samples";

List<GoldenCase> cases = Directory.GetFiles(samples, "*.expected.json").Order()
    .Select(path => JsonSerializer.Deserialize<GoldenCase>(File.ReadAllText(path))!)
    .ToList();

var data = new MasterData(
    suppliers:
    [
        new("DE123456789", "Delta Freight GmbH", "DE"),
        new("NL123456789B01", "Lumen Office BV", "NL"),
        new("SE556677889901", "Nordic Paper AB", "SE"),
        new("1234567890", "Anka Temizlik Ltd. Şti.", "TR"),
        new("9876543217", "Başkent Kırtasiye A.Ş.", "TR"),
        new("1111111114", "Ege Güvenlik Hizmetleri A.Ş.", "TR"),
    ],
    orders: cases
        .Where(c => c.Invoice.PurchaseOrder is not null)
        .Select(c => new PurchaseOrder(c.Invoice.PurchaseOrder!, c.Invoice.SupplierVatId, c.Invoice.Net,
                                       c.Invoice.Currency, FullyInvoiced: false))
        .Select(o => o.Number switch
        {
            "PO-76" => o with { FullyInvoiced = true },
            "PO-79" => o with { NetAmount = Math.Round(o.NetAmount * 0.8m, 2) },
            _ => o,
        }));

List<MatchResult> processed = cases.Select(c => InvoiceMatching.Match(c.Invoice, data)).ToList();

// The server has NO model: the client brings the AI.
// ReviewAssistant's chat client is only used by AskAsync, which the server never calls.
IEnumerable<McpServerTool> tools = new ReviewAssistant(null!, processed, data).Tools
    .OfType<AIFunction>()
    .Select(f => McpServerTool.Create(f))
    .ToList();

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools(tools);

await builder.Build().RunAsync();