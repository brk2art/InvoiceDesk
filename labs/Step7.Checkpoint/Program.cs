using System.Diagnostics;
using System.Text.Json;
using InvoiceDesk.Ai;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using OllamaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage:
//   dotnet run -- start 04-DE      run until a person is needed, save a checkpoint, exit
//   dotnet run -- answer 04-DE y   later, a new process: resume from the checkpoint and answer (y/n)
string command = args.ElementAtOrDefault(0) ?? "start";
string id = args.ElementAtOrDefault(1) ?? "04-DE";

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
    new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) }, "llama3.2"));

// Checkpoints are saved as JSON files; both processes build the SAME workflow (same structure and IDs)
using var store = new FileSystemJsonCheckpointStore(new DirectoryInfo("checkpoints"));
CheckpointManager checkpoints = CheckpointManager.CreateJson(store);
var workflow = BuildWorkflow(extractor, data);

if (command == "start")
{
    Console.WriteLine($"=== {id}: start ===");
    string text = ReadPdf(Path.Combine("samples", $"{id}.pdf"));

    await using StreamingRun run = await InProcessExecution.RunStreamingAsync(workflow, text, checkpoints, sessionId: id);
    await foreach (WorkflowEvent evt in run.WatchStreamAsync(blockOnPendingRequest: false))   // stop at the open question
    {
        switch (evt)
        {
            case RequestInfoEvent request when request.Request.TryGetDataAs(out ReviewRequest? review):
                Show(review!);
                Console.WriteLine($"  paused and saved. Later: dotnet run --project labs/Step7.Checkpoint -- answer {id} y");
                break;
            case WorkflowOutputEvent output:
                Console.WriteLine($"  → {output.Data}");
                break;
        }
    }
}
else
{
    bool approved = args.ElementAtOrDefault(2) == "y";
    Console.WriteLine($"=== {id}: answer ===");

    CheckpointInfo? saved = await checkpoints.GetLatestCheckpointAsync(id);
    if (saved is null)
    {
        Console.WriteLine("  nothing saved for this invoice");
        return;
    }

    await using StreamingRun run = await InProcessExecution.ResumeStreamingAsync(workflow, saved, checkpoints);
    await foreach (WorkflowEvent evt in run.WatchStreamAsync())
    {
        switch (evt)
        {
            case RequestInfoEvent request when request.Request.TryGetDataAs(out ReviewRequest? review):
                Console.WriteLine("  resumed from the checkpoint, the question is still open:");
                Show(review!);
                Console.WriteLine($"  the person says: {(approved ? "approve" : "send back")}");
                await run.SendResponseAsync(request.Request.CreateResponse(approved));
                break;
            case WorkflowOutputEvent output:
                Console.WriteLine($"  → {output.Data}");
                return;
        }
    }
}

// ---------------------------------------------------------------------------------------------

static Workflow BuildWorkflow(InvoiceExtractor extractor, MasterData data)
{
    var extract = new ExtractExecutor(extractor);
    var check = new CheckExecutor(data);
    var approval = RequestPort.Create<ReviewRequest, bool>("HumanApproval");
    var decide = new DecideExecutor();

    return new WorkflowBuilder(extract)
        .AddEdge(extract, check)
        .AddEdge(check, approval)
        .AddEdge(approval, decide)
        .WithOutputFrom(check, decide)
        .Build();
}

static void Show(ReviewRequest review)
{
    Console.WriteLine($"  {review.InvoiceNumber} needs a person:");
    foreach (string reason in review.Reasons) Console.WriteLine($"    - {reason}");
}

static string ReadPdf(string path)
{
    using PdfDocument pdf = PdfDocument.Open(path);
    return string.Join("\n", pdf.GetPages().Select(page => ContentOrderTextExtractor.GetText(page)));
}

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
            null => throw new UnreachableException(),
        };
    }
}

// Step 2 — C#: the rules decide. Valid or Rejected → done. NeedsReview → ask a person.
[SendsMessage(typeof(ReviewRequest))]
[YieldsOutput(typeof(string))]
internal sealed partial class CheckExecutor(MasterData data) : Executor<Reading>("Check")
{
    public override async ValueTask HandleAsync(Reading reading, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        if (reading.Invoice is not Invoice invoice)
        {
            await context.SendMessageAsync(new ReviewRequest("?", [$"could not read the invoice: {reading.Error}"]), cancellationToken: cancellationToken);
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
                await context.SendMessageAsync(new ReviewRequest(invoice.Number, review.Reasons), cancellationToken: cancellationToken);
                break;
        }
    }
}

// Step 3 — the person's answer becomes the outcome
[YieldsOutput(typeof(string))]
internal sealed partial class DecideExecutor() : Executor<bool>("Decide")
{
    public override async ValueTask HandleAsync(bool approved, IWorkflowContext context, CancellationToken cancellationToken = default) =>
        await context.YieldOutputAsync(approved ? "approved by a person" : "sent back by a person", cancellationToken);
}