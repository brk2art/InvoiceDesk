using System.Diagnostics;
using System.Text.Json;
using InvoiceDesk.Ai;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using OllamaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

Console.OutputEncoding = System.Text.Encoding.UTF8;
const int FieldsPerInvoice = 14;

// Usage:
//   dotnet run -- --model llama3.2           run the golden set, save a report
//   dotnet run -- --compare a.json b.json    compare two saved reports
if (args.Contains("--compare"))
{
    string[] files = [.. args.SkipWhile(a => a != "--compare").Skip(1).Take(2)];
    Compare(Load(files[0]), Load(files[1]));
    return 0;
}

string model = args.SkipWhile(a => a != "--model").Skip(1).FirstOrDefault() ?? "llama3.2";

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

List<CaseResult> results = [];
foreach (GoldenCase golden in cases)
{
    string text = ReadPdf(Path.Combine("samples", $"{golden.Id}.pdf"));
    var clock = Stopwatch.StartNew();
    Extraction extraction = await extractor.ExtractAsync(text);
    clock.Stop();

    string expected = Verdict(InvoiceMatching.Match(golden.Invoice, data).Result);
    (string verdict, List<string> wrong) = extraction switch
    {
        Invoice invoice => (Verdict(InvoiceMatching.Match(invoice, data).Result), WrongFields(golden.Invoice, invoice)),
        ExtractionFailed failed => ("Failed", new List<string> { $"(extraction failed: {failed})" }),
        null => throw new UnreachableException(),
    };

    var result = new CaseResult(golden.Id, expected, verdict, wrong, Math.Round(clock.Elapsed.TotalSeconds, 1));
    results.Add(result);
    Console.WriteLine($"{(verdict == expected ? "✓" : "✗")} {golden.Id} {verdict,-12} (expected {expected}) {result.Seconds} s" +
                      (wrong.Count > 0 ? "  wrong: " + string.Join("; ", wrong) : ""));
}

// Save the report: every run leaves a file you can compare later
var report = new Report(model, DateTime.Now, results);
Directory.CreateDirectory("evals/results");
string file = $"evals/results/{model.Replace(':', '-')}-{report.At:yyyyMMdd-HHmmss}.json";
File.WriteAllText(file, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

Summary(report);
Console.WriteLine($"\nsaved {file}");

// Gate: exit code 1 makes the CI job fail
int minVerdicts = int.Parse(args.SkipWhile(a => a != "--min-verdicts").Skip(1).FirstOrDefault() ?? "0");
int minFields = int.Parse(args.SkipWhile(a => a != "--min-fields").Skip(1).FirstOrDefault() ?? "0");

int verdictsRight = results.Count(c => c.Verdict == c.Expected);
int fieldsRight = results.Sum(c => c.Verdict == "Failed" ? 0 : FieldsPerInvoice - c.Wrong.Count);
List<string> wronglyValid = [.. results.Where(c => c.Verdict == "Valid" && c.Expected != "Valid").Select(c => c.Id)];

List<string> failures = [];
if (wronglyValid.Count > 0) failures.Add($"broken invoice(s) called Valid: {string.Join(", ", wronglyValid)}");
if (verdictsRight < minVerdicts) failures.Add($"verdicts {verdictsRight} < {minVerdicts}");
if (fieldsRight < minFields) failures.Add($"fields {fieldsRight} < {minFields}");

if (failures.Count > 0)
{
    Console.WriteLine($"\nGATE FAILED: {string.Join(" · ", failures)}");
    return 1;
}
Console.WriteLine($"\nGATE PASSED (verdicts ≥ {minVerdicts}, fields ≥ {minFields}, no broken invoice called Valid)");
return 0;

// ---------------------------------------------------------------------------------------------

static void Summary(Report r)
{
    int verdicts = r.Results.Count(c => c.Verdict == c.Expected);
    int fields = r.Results.Sum(c => c.Verdict == "Failed" ? 0 : FieldsPerInvoice - c.Wrong.Count);
    Console.WriteLine($"\n{r.Model} ({r.At:g}): verdicts {verdicts}/{r.Results.Count} · fields {fields}/{r.Results.Count * FieldsPerInvoice}");

    // Which fields go wrong most: tells you where to look
    foreach (var field in r.Results.SelectMany(c => c.Wrong)
                                   .Where(w => !w.StartsWith('('))
                                   .GroupBy(w => w.Split(' ')[0])
                                   .OrderByDescending(g => g.Count()))
        Console.WriteLine($"  {field.Key,-14} wrong in {field.Count()} invoice(s)");
}

static void Compare(Report a, Report b)
{
    Console.WriteLine($"A = {a.Model} ({a.At:g})    B = {b.Model} ({b.At:g})\n");
    foreach (CaseResult ca in a.Results)
    {
        CaseResult? cb = b.Results.FirstOrDefault(c => c.Id == ca.Id);
        if (cb is null) continue;

        string? change = (ca.Verdict == ca.Expected, cb.Verdict == cb.Expected) switch
        {
            (false, true) => "fixed",
            (true, false) => "BROKEN",
            _ when !ca.Wrong.SequenceEqual(cb.Wrong) => "differs",
            _ => null,
        };
        if (change is null) continue;

        Console.WriteLine($"{change,-8}{ca.Id}");
        Console.WriteLine($"     A: {ca.Verdict,-12} {string.Join("; ", ca.Wrong)}");
        Console.WriteLine($"     B: {cb.Verdict,-12} {string.Join("; ", cb.Wrong)}");
    }
    Summary(a);
    Summary(b);
}

static Report Load(string path) => JsonSerializer.Deserialize<Report>(File.ReadAllText(path))!;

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

record CaseResult(string Id, string Expected, string Verdict, List<string> Wrong, double Seconds);
record Report(string Model, DateTime At, List<CaseResult> Results);