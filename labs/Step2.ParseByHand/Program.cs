using System.Diagnostics;
using System.Text.Json;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using Microsoft.Extensions.AI;
using OllamaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

Console.OutputEncoding = System.Text.Encoding.UTF8;

IChatClient client = new OllamaApiClient(new Uri("http://localhost:11434"), "llama3.2");
string samples = args.Length > 0 ? args[0] : "samples";

// Fail loudly: a missing field or a null where the type says non-null is an error, not a silent 0
var strict = new JsonSerializerOptions
{
    PropertyNameCaseInsensitive = true,
    RespectRequiredConstructorParameters = true,
    RespectNullableAnnotations = true,
};

// Fixed instructions first, the changing invoice last (prompt caching, step 1)
const string Instructions = """
    Extract the invoice below as JSON with exactly these fields:
    Number, SupplierName, SupplierCountry (two letters), SupplierVatId,
    IssueDate and DueDate (yyyy-MM-dd), PurchaseOrder (or null), Currency,
    Net, VatRate (0.20 for 20 %), Vat, Withholding (0 if none), Total (the amount to pay),
    Lines: a list of { Description, Quantity, UnitPrice, Amount }.
    Numbers as plain JSON numbers. Return only the JSON.
    """;

int total = 0, parsed = 0, verdictRight = 0;

foreach (string pdfPath in Directory.GetFiles(samples, "*.pdf").Order())
{
    total++;
    string id = Path.GetFileNameWithoutExtension(pdfPath);
    GoldenCase golden = JsonSerializer.Deserialize<GoldenCase>(
        File.ReadAllText(Path.Combine(samples, $"{id}.expected.json")))!;

    string text = ReadPdf(pdfPath);

    var watch = Stopwatch.StartNew();
    ChatResponse response = await client.GetResponseAsync($"{Instructions}\n\n{text}", new ChatOptions { Temperature = 0 });
    long ms = watch.ElapsedMilliseconds;

    try
    {
        Invoice invoice = JsonSerializer.Deserialize<Invoice>(response.Text, strict)!;
        parsed++;

        string verdict = Verdict(InvoiceRules.Check(invoice));
        bool right = verdict == golden.ExpectedVerdict;
        if (right) verdictRight++;

        Console.WriteLine($"{id}  parsed      {ms,6} ms  total {invoice.Total} (truth {golden.Invoice.Total})  " +
                          $"{verdict} {(right ? "✓" : "✗ expected " + golden.ExpectedVerdict)}");
    }
    catch (JsonException ex)
    {
        string start = response.Text.Length > 90 ? response.Text[..90] : response.Text;
        Console.WriteLine($"{id}  NOT PARSED  {ms,6} ms  {ex.Message.Split(". Path")[0]}");
        Console.WriteLine($"        answer starts: {start.ReplaceLineEndings(" ")}");
    }
}

Console.WriteLine($"\nParsed {parsed}/{total}   right verdict {verdictRight}/{total}");

// PdfPig reads the text layer of the PDF, in reading order, with line breaks
static string ReadPdf(string path)
{
    using PdfDocument pdf = PdfDocument.Open(path);
    return string.Join("\n", pdf.GetPages().Select(page => ContentOrderTextExtractor.GetText(page)));
}

static string Verdict(CheckResult result) => result switch
{
    Valid => "Valid",
    NeedsReview => "NeedsReview",
    Rejected => "Rejected",
};
