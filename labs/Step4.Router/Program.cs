using System.Diagnostics;
using System.Text.Json;
using InvoiceDesk.Ai;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using Microsoft.Extensions.AI;
using OllamaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage: dotnet run -- [--library] [--all-strong]
bool useLibrary = args.Contains("--library");
bool allStrong = args.Contains("--all-strong");

// Two complete pipelines: a model + its own tool loop. The router picks one of them, once per request.
IChatClient fast = Pipeline("llama3.2");
IChatClient strong = Pipeline("qwen2.5:7b");

IChatClient router;
if (allStrong)
{
    router = strong;   // the baseline: no routing, everything on the strong model
}
else if (useLibrary)
{
#pragma warning disable MEAI001   // RoutingChatClient is experimental: using it is an explicit opt-in
    router = RoutingChatClient.Create((context, cancellationToken) =>
        ValueTask.FromResult(Policy.Choose(context.ChatOptions, "RoutingChatClient") == "strong" ? strong : fast));
#pragma warning restore MEAI001
}
else
{
    router = new PolicyRouter(fast, strong);   // my own router
}

Console.WriteLine(allStrong ? "Mode: everything on qwen2.5:7b" : useLibrary ? "Mode: RoutingChatClient" : "Mode: my PolicyRouter");

// The golden set, matched against our own data (as in step 3)
List<GoldenCase> cases = Directory.GetFiles("samples", "*.expected.json").Order()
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
                                       c.Invoice.Currency, FullyInvoiced: false)));

var assistant = new ReviewAssistant(router, cases.Select(c => InvoiceMatching.Match(c.Invoice, data)), data);

var total = Stopwatch.StartNew();

// Mixed traffic, like a real day: questions that need tools, and plain text tasks that don't
await Timed("Question (tools)", () => assistant.AskAsync("Compare the net amount of invoice INV-2047 with the net amount on its purchase order."));
await Timed("Summary (no tools)", () => router.GetResponseAsync($"Summarize this invoice in two sentences for a colleague:\n{ReadPdf("01-DE")}"));
await Timed("Question (tools)", () => assistant.AskAsync("Which invoices from Nordic Paper need review, and why?"));
await Timed("Summary (no tools)", () => router.GetResponseAsync($"Summarize this invoice in two sentences for a colleague:\n{ReadPdf("12-SE")}"));

Console.WriteLine($"\nTotal {total.Elapsed.TotalSeconds:F0} s");

static async Task Timed(string label, Func<Task<ChatResponse>> request)
{
    Console.WriteLine($"\n=== {label}");
    var watch = Stopwatch.StartNew();
    ChatResponse response = await request();
    Console.WriteLine($"  {watch.ElapsedMilliseconds} ms: {response.Text}");
}

static IChatClient Pipeline(string model) =>
    new ChatClientBuilder(new OllamaApiClient(
            new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) }, model))
        .UseFunctionInvocation(configure: f => f.MaximumIterationsPerRequest = 5)
        .Build();

static string ReadPdf(string id)
{
    using PdfDocument pdf = PdfDocument.Open(Path.Combine("samples", $"{id}.pdf"));
    return string.Join("\n", pdf.GetPages().Select(page => ContentOrderTextExtractor.GetText(page)));
}

// The policy, in one place, with its reasons: from my own measurements
static class Policy
{
    public static string Choose(ChatOptions? options, string who)
    {
        (string route, string why) = options?.Tools is { Count: > 0 }
            ? ("strong", "the request uses tools; llama3.2 faked tool calls and didn't chain (step 3)")
            : ("fast", "no tools; a short text task, the fast model is enough");

        Console.WriteLine($"  {who} → {route}: {why}");
        return route;
    }
}

// Routing by hand: an IChatClient that forwards each request to another IChatClient, chosen by the policy
sealed class PolicyRouter(IChatClient fast, IChatClient strong) : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Pick(options).GetResponseAsync(messages, options, cancellationToken);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Pick(options).GetStreamingResponseAsync(messages, options, cancellationToken);

    private IChatClient Pick(ChatOptions? options) =>
        Policy.Choose(options, "PolicyRouter") == "strong" ? strong : fast;

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}