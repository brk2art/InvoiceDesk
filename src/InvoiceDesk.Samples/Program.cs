using System.Text.Encodings.Web;
using System.Text.Json;
using InvoiceDesk.Samples;
using QuestPDF.Infrastructure;

QuestPDF.Settings.License = LicenseType.Community;   // free for individuals and small companies: check the terms

string folder = args.Length > 0 ? args[0] : "samples";
Directory.CreateDirectory(folder);

var json = new JsonSerializerOptions
{
    WriteIndented = true,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // keep ş, ğ, ı readable instead of \u015F
};

foreach (GoldenCase golden in SampleData.Create())
{
    InvoicePdf.Save(golden.Invoice, golden.Language == "tr", Path.Combine(folder, $"{golden.Id}.pdf"));
    File.WriteAllText(Path.Combine(folder, $"{golden.Id}.expected.json"), JsonSerializer.Serialize(golden, json));

    Console.WriteLine($"{golden.Id}  {golden.Language}  {golden.ExpectedVerdict,-12} {golden.Mistake}");
}

Console.WriteLine($"\nWritten to {Path.GetFullPath(folder)}");