using System.Diagnostics;
using System.Text.Json;
using InvoiceDesk.Ai;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using Microsoft.Extensions.AI;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage: dotnet run -- [samples folder] [model]
string samples = args.Length > 0 ? args[0] : "samples";
string model = args.Length > 1 ? args[1] : "llama3.2";

List<GoldenCase> cases = Directory.GetFiles(samples, "*.expected.json").Order()
    .Select(path => JsonSerializer.Deserialize<GoldenCase>(File.ReadAllText(path))!)
    .ToList();

// Our own data. Two purchase orders are "wrong" on purpose, so matching has something to find.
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
            "PO-76" => o with { FullyInvoiced = true },             // INV-2046: the order is already used up
            "PO-79" => o with { NetAmount = Math.Round(o.NetAmount * 0.8m, 2) },   // INV-2049: the order is 20 % smaller than the invoice
            _ => o,
        }));

// The invoices as if already processed: matched in C# against our data (step 2 measured extraction on its own)
List<MatchResult> processed = cases.Select(c => InvoiceMatching.Match(c.Invoice, data)).ToList();

var http = new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) };
IChatClient client = new ChatClientBuilder(new OllamaApiClient(http, model))
    .UseFunctionInvocation(configure: f => f.MaximumIterationsPerRequest = 5)
    .Use(inner => new ToolLogger(inner))   // inside the loop: shows every tool the model asks for
    .Build();

var assistant = new ReviewAssistant(client, processed, data);

Console.WriteLine($"Model: {model}. Invoices needing review: {processed.Count(m => m.Result is not Valid)}/{processed.Count}");

string[] questions =
[
    "Why was INV-2044 flagged?",
    "Which invoices from Nordic Paper need review, and why?",
    "Compare the net amount of invoice INV-2047 with the net amount on its purchase order.",
    "Is invoice ABC2026000000018 from a supplier we know?",
];

foreach (string question in questions)
{
    Console.WriteLine($"\n=== {question}");
    var watch = Stopwatch.StartNew();
    ChatResponse response = await assistant.AskAsync(question);
    Console.WriteLine($"  answer ({watch.ElapsedMilliseconds} ms): {response.Text}");
}

// Inside UseFunctionInvocation: prints each tool request the model makes, round by round
sealed class ToolLogger(IChatClient inner) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ChatResponse response = await base.GetResponseAsync(messages, options, cancellationToken);

        foreach (FunctionCallContent call in response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>())
            Console.WriteLine($"  model asks: {call.Name}({JsonSerializer.Serialize(call.Arguments)})");

        return response;
    }
}