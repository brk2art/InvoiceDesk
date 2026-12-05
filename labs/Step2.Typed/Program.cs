using System.Diagnostics;
using System.Text.Json;
using InvoiceDesk.Ai;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using OllamaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage: dotnet run -- [samples folder] [model] [model] ...
string samples = args.Length > 0 ? args[0] : "samples";
string[] models = args.Length > 1 ? args[1..] : ["llama3.2", "qwen2.5:7b"];

List<GoldenCase> cases = Directory.GetFiles(samples, "*.expected.json").Order()
    .Select(path => JsonSerializer.Deserialize<GoldenCase>(File.ReadAllText(path))!)
    .ToList();

const int FieldsPerInvoice = 13;

foreach (string model in models)
{
    Console.WriteLine($"\n=== {model} ===");

    // A 7B model on this machine can take over 100 s (HttpClient's default timeout)
    var http = new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) };
    var extractor = new InvoiceExtractor(new OllamaApiClient(http, model));

    int shapeOk = 0, fieldsRight = 0, verdictRight = 0;
    var times = new List<long>();

    foreach (GoldenCase golden in cases)
    {
        string text = ReadPdf(Path.Combine(samples, $"{golden.Id}.pdf"));

        var watch = Stopwatch.StartNew();
        Extraction result;
        try
        {
            result = await extractor.ExtractAsync(text);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // The model didn't answer: an infrastructure error, not a wrong extraction
            times.Add(watch.ElapsedMilliseconds);
            Console.WriteLine($"{golden.Id}  {times[^1],6} ms  ERROR  {ex.GetType().Name}");
            continue;
        }
        times.Add(watch.ElapsedMilliseconds);

        // The union has exactly two cases, plus "empty", which ExtractAsync never returns
        string line = result switch
        {
            Invoice invoice => Score(golden, invoice),
            ExtractionFailed failed => $"FAILED  {failed.Reason}",
            null => throw new UnreachableException("ExtractAsync never returns an empty Extraction."),
        };
        Console.WriteLine($"{golden.Id}  {times[^1],6} ms  {line}");
    }

    long[] warm = times.Skip(1).Order().ToArray();
    Console.WriteLine($"Schema OK {shapeOk}/{cases.Count}   " +
                      $"fields right {fieldsRight}/{cases.Count * FieldsPerInvoice} " +
                      $"({100.0 * fieldsRight / (cases.Count * FieldsPerInvoice):F0}%)   " +
                      $"verdict right {verdictRight}/{cases.Count}");
    Console.WriteLine($"Time: first {times[0]} ms, then median {(warm.Length > 0 ? warm[warm.Length / 2] : 0)} ms");

    string Score(GoldenCase golden, Invoice invoice)
    {
        shapeOk++;
        List<string> wrong = WrongFields(golden.Invoice, invoice);
        fieldsRight += FieldsPerInvoice - wrong.Count;

        CheckResult check = InvoiceRules.Check(invoice);
        string verdict = Verdict(check);
        bool right = verdict == golden.ExpectedVerdict;
        if (right) verdictRight++;

        // When the verdict is wrong, show what the rules saw: it can be more than my 12 fields
        string why = !right && check is NeedsReview review ? $"  rules: {string.Join(" | ", review.Reasons)}" : "";

        return $"{verdict,-12}{(right ? "✓" : "✗")}  wrong: {(wrong.Count == 0 ? "-" : string.Join("; ", wrong))}{why}";
    }
}

// Compare what the model read with what is really printed on the PDF, and show both values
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