using System.Diagnostics;
using System.Text.Json;
using InvoiceDesk.Ai;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using Microsoft.Agents.AI.Workflows;
using OllamaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage: dotnet run -- [--model llama3.2]
string model = args.SkipWhile(a => a != "--model").Skip(1).FirstOrDefault() ?? "llama3.2";
string[] ids = ["01-DE", "04-DE", "15-TR"];   // clean · wrong total · old 18% KDV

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

var extractor = new InvoiceExtractor(new OllamaApiClient(
    new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) }, model));

foreach (string id in ids)
{
    GoldenCase golden = cases.Single(c => c.Id == id);
    Console.WriteLine($"\n=== {id} (planted mistake: {golden.Mistake ?? "none"}) ===");
    string outcome = await RunAsync(extractor, data, ReadPdf(Path.Combine("samples", $"{id}.pdf")));
    Console.WriteLine($"  → {outcome}");
}

// ---------------------------------------------------------------------------------------------

static async Task<string> RunAsync(InvoiceExtractor extractor, MasterData data, string text)
{
    // A fresh workflow per invoice: Extract → Check → (HumanApproval → Decide)
    var extract = new ExtractExecutor(extractor);
    var check = new CheckExecuter(data);
    var approval = RequestPort.Create<ReviewRequest, bool>("HumanApproval");
    var decide = new DecideExecutor();

    var workflow = new WorkflowBuilder(extract)
        .AddEdge(extract, check)
        .AddEdge(check, approval)
        .AddEdge(approval, decide)
        .WithOutputFrom(check, decide)
        .Build();

    await using StreamingRun run = await InProcessExecution.RunStreamingAsync(workflow, text);
    await foreach (WorkflowEvent evt in run.WatchStreamAsync())
    {
        switch (evt)
        {
            case RequestInfoEvent request: // the workflow is paused, waiting for a person
                Console.Write("  approve? (y/n) ");
                bool approved = Console.ReadLine()?.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) == true;
                await run.SendResponseAsync(request.Request.CreateResponse(approved));
                break;

            case WorkflowOutputEvent output:
                return output.Data?.ToString() ?? "";
        }
    }
    return "(ended without an outcome)";
}

static string ReadPdf(string path)
{
    using PdfDocument pdf = PdfDocument.Open(path);
    return string.Join("\n", pdf.GetPages().Select(page => ContentOrderTextExtractor.GetText(page)));
}

// Messages between the steps
record Reading(Invoice? Invoice, string? Error);
record ReviewRequest(string InvoiceNumber, IReadOnlyList<string> Reasons);

// Step 1 — AI: read the invoice text into a C# object
internal sealed class ExtractExecutor(InvoiceExtractor extractor) : Executor<string, Reading>("Extract")
{
    public override async ValueTask<Reading> HandleAsync(string text, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        Extraction extraction = await extractor.ExtractAsync(text);
        return extraction switch
        {
            Invoice invoice => new Reading(invoice, null),
            ExtractionFailed failed => new Reading(null, failed.ToString()),
            null => throw new UnreachableException()
        };
    }
}

// Step 2 — C#: the rules decide. Valid or Rejected → done. NeedsReview → ask a person.
[SendsMessage(typeof(ReviewRequest))]
[YieldsOutput(typeof(string))]
internal sealed partial class CheckExecuter(MasterData data) : Executor<Reading>("Check")
{
    public override async ValueTask HandleAsync(Reading reading, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        if(reading.Invoice is not Invoice invoice)
        {
            await AskPersonAsync(new ReviewRequest("?", [$"could not read the invoice: {reading.Error}"]));
            return;
        }

        switch (InvoiceMatching.Match(invoice, data).Result)
        {
            case Valid:
                await context.YieldOutputAsync($"{invoice.Number}: approved automatically (all rules passed)", cancellationToken);
                break;
            case Rejected rejected:
                await context.YieldOutputAsync($"{invoice.Number}: rejected by the rules ({rejected.Reason})", cancellationToken);
                break;
            case NeedsReview review:
                await AskPersonAsync(new ReviewRequest(invoice.Number, review.Reasons));
                break;
        }

        async ValueTask AskPersonAsync(ReviewRequest request)
        {
            Console.WriteLine($"  {request.InvoiceNumber} needs a person:");
            foreach (string reason in request.Reasons) Console.WriteLine($"    - {reason}");
            await context.SendMessageAsync(request, cancellationToken: cancellationToken);
        }
    }
}

// Step 3 — the person's answer becomes the outcome
[YieldsOutput(typeof(string))]
internal sealed partial class DecideExecutor() : Executor<bool>("Decide")
{
    public override async ValueTask HandleAsync(bool approved, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        await context.YieldOutputAsync(approved ? "approved by a person" : "sent back by a person", cancellationToken);
    }
}

