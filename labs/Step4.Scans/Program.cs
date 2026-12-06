using System.Diagnostics;
using System.Text.Json;
using InvoiceDesk.Ai;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using OllamaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage: dotnet run -- [--text] [--model qwen2.5vl:3b] [--only TR]
//   default: the model reads the PNG (a scan)
//   --text:  the SAME model reads PdfPig's text, as a control: is it the pixels, or the model?
bool fromText = args.Contains("--text");
string model = args.SkipWhile(a => a != "--model").Skip(1).FirstOrDefault() ?? "qwen2.5vl:3b";
string? only = args.SkipWhile(a => a != "--only").Skip(1).FirstOrDefault();

List<GoldenCase> cases = Directory.GetFiles("samples", "*.expected.json").Order()
    .Select(path => JsonSerializer.Deserialize<GoldenCase>(File.ReadAllText(path))!)
    .Where(c => only is null || c.Id.Contains(only))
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

Console.WriteLine($"Model: {model}, input: {(fromText ? "PdfPig text (control)" : "PNG image (scan)")}");

const int FieldsPerInvoice = 14;
int shapeOk = 0, verdictRight = 0, fieldsRight = 0;
var times = new List<long>();

foreach (GoldenCase golden in cases)
{
    string expected = Verdict(InvoiceMatching.Match(golden.Invoice, data).Result);

    var watch = Stopwatch.StartNew();
    Extraction result = fromText
        ? await extractor.ExtractAsync(ReadPdf(golden.Id))
        : await extractor.ExtractFromImageAsync(await File.ReadAllBytesAsync(Path.Combine("samples", $"{golden.Id}.png")));
    times.Add(watch.ElapsedMilliseconds);

    string line = result switch
    {
        Invoice invoice => Score(golden, invoice, expected),
        ExtractionFailed failed => $"FAILED  {failed.Reason}",
        null => throw new UnreachableException("Extraction is never empty."),
    };
    Console.WriteLine($"{golden.Id}  {times[^1],6} ms  {line}");
}

long[] warm = times.Skip(1).Order().ToArray();
Console.WriteLine($"\nSchema OK {shapeOk}/{cases.Count}   fields right {fieldsRight}/{cases.Count * FieldsPerInvoice}   " +
                  $"verdict right {verdictRight}/{cases.Count}");
Console.WriteLine($"Time: first {times[0]} ms, then median {(warm.Length > 0 ? warm[warm.Length / 2] : 0)} ms");

string Score(GoldenCase golden, Invoice invoice, string expected)
{
    shapeOk++;
    List<string> wrong = WrongFields(golden.Invoice, invoice);
    fieldsRight += FieldsPerInvoice - wrong.Count;

    MatchResult match = InvoiceMatching.Match(invoice, data);
    string verdict = Verdict(match.Result);
    bool right = verdict == expected;
    if (right) verdictRight++;

    string why = !right && match.Result is NeedsReview review ? "  rules: " + string.Join(" | ", review.Reasons) : "";
    return $"{verdict,-12}{(right ? "✓" : "✗")}  wrong: {(wrong.Count == 0 ? "-" : string.Join("; ", wrong))}{why}";
}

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

static string ReadPdf(string id)
{
    using PdfDocument pdf = PdfDocument.Open(Path.Combine("samples", $"{id}.pdf"));
    return string.Join("\n", pdf.GetPages().Select(page => ContentOrderTextExtractor.GetText(page)));
}

static string Verdict(CheckResult result) => result switch
{
    Valid => "Valid",
    NeedsReview => "NeedsReview",
    Rejected => "Rejected",
};