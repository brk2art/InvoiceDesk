using System.Diagnostics;
using System.Text.Json;
using InvoiceDesk.Ai;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using OllamaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage: dotnet run -- [--batch] [--only TR]
bool batch = args.Contains("--batch");
string? only = args.SkipWhile(a => a != "--only").Skip(1).FirstOrDefault();

List<GoldenCase> cases = Directory.GetFiles("samples", "*.expected.json").Order()
    .Select(path => JsonSerializer.Deserialize<GoldenCase>(File.ReadAllText(path))!)
    .Where(c => only is null || c.Id.Contains(only))
    .ToList();

// Our own data: the golden set's suppliers, and a correct purchase order for every EU invoice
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

var cascade = new ExtractionCascade(Extractor("llama3.2"), Extractor("qwen2.5:7b"), data);
List<string> texts = cases.Select(c => ReadPdf(Path.Combine("samples", $"{c.Id}.pdf"))).ToList();

Console.WriteLine(batch ? "Mode: batch (all fast readings first, then strong)" : "Mode: one invoice at a time");

// Time the whole run: on this machine single invoices vary too much to compare
var total = Stopwatch.StartNew();
IReadOnlyList<CascadeResult> results = batch ? await cascade.ExtractManyAsync(texts, new ConsoleProgress()) : await OneByOne();
total.Stop();

const int FieldsPerInvoice = 14;
int verdictRight = 0, fieldsRight = 0, strongUsed = 0;

for (int i = 0; i < cases.Count; i++)
{
    GoldenCase golden = cases[i];
    CascadeResult result = results[i];

    // The right answer: the TRUE invoice, matched against our data
    string expected = Verdict(InvoiceMatching.Match(golden.Invoice, data).Result);
    string verdict = Verdict(result.Verdict);
    bool right = verdict == expected;
    if (right) verdictRight++;
    if (result.Route == "strong") strongUsed++;

    List<string> wrong = result.Final is Invoice invoice ? WrongFields(golden.Invoice, invoice) : ["(no invoice)"];
    fieldsRight += result.Final is Invoice ? FieldsPerInvoice - wrong.Count : 0;

    string why = !right && result.Verdict is NeedsReview review ? "  rules: " + string.Join(" | ", review.Reasons) : "";
    Console.WriteLine($"{golden.Id}  {result.Route,-6}  {verdict,-12}{(right ? "✓" : "✗")}  {result.Why}" +
                      $"{(wrong.Count > 0 ? "  wrong: " + string.Join("; ", wrong) : "")}{why}");
}

Console.WriteLine($"\nVerdict right {verdictRight}/{cases.Count}   fields right {fieldsRight}/{cases.Count * FieldsPerInvoice}   " +
                  $"strong model used {strongUsed}/{cases.Count}   total {total.Elapsed.TotalMinutes:F1} min");
Console.WriteLine("Before (all 20): llama3.2 alone 12/20 in ≈1.8 min · qwen2.5:7b alone 19/20 in ≈17 min · " +
                  "cascade one by one 14/20 in 24.7 min (before the empty-PO fix)");

async Task<IReadOnlyList<CascadeResult>> OneByOne()
{
    var list = new List<CascadeResult>();
    foreach (string text in texts)
        list.Add(await cascade.ExtractAsync(text));
    return list;
}

static InvoiceExtractor Extractor(string model) =>
    new(new OllamaApiClient(new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) }, model));

static List<string> WrongFields(Invoice truth, Invoice got)
{
    var wrong = new List<string>();
    void Check<T>(string name, T gotValue, T truthValue)
    {
        if (!EqualityComparer<T>.Default.Equals(gotValue, truthValue))
            wrong.Add($"{name} {gotValue} (truth {truthValue})");
    }

    Check("Number", got.Number, truth.Number);
    Check("Supplier", got.SupplierName, truth.SupplierName);
    Check("Country", got.SupplierCountry, truth.SupplierCountry);
    Check("VatId", got.SupplierVatId, truth.SupplierVatId);
    Check("PurchaseOrder", got.PurchaseOrder, truth.PurchaseOrder);
    Check("IssueDate", got.IssueDate, truth.IssueDate);
    Check("DueDate", got.DueDate, truth.DueDate);
    Check("Currency", got.Currency, truth.Currency);
    Check("Net", got.Net, truth.Net);
    Check("VatRate", got.VatRate, truth.VatRate);
    Check("Vat", got.Vat, truth.Vat);
    Check("Withholding", got.Withholding, truth.Withholding);
    Check("Total", got.Total, truth.Total);
    Check("Lines", got.Lines?.Count ?? 0, truth.Lines.Count);
    return wrong;
}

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

// A synchronous IProgress: each report is printed immediately, in order
sealed class ConsoleProgress : IProgress<string>
{
    public void Report(string value) => Console.WriteLine(value);
}