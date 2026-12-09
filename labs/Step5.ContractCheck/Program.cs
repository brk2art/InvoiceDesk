using System.Diagnostics;
using System.Numerics.Tensors;
using Microsoft.Extensions.AI;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage: dotnet run -- [--model qwen2.5:7b] [--top 3]
string chatModel = args.SkipWhile(a => a != "--model").Skip(1).FirstOrDefault() ?? "qwen2.5:7b";
int top = int.Parse(args.SkipWhile(a => a != "--top").Skip(1).FirstOrDefault() ?? "3");

var http = new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) };
IEmbeddingGenerator<string, Embedding<float>> embedder = new OllamaApiClient(http, "bge-m3");
IChatClient chat = new OllamaApiClient(http, chatModel);

// Master data: which supplier has which contract. C# decides this, not the search.
Dictionary<string, string> contractOf = new()
{
    ["DE123456789"] = "delta-freight",
    ["SE556677889901"] = "nordic-paper",
    ["1234567890"] = "anka-temizlik",
    ["9876543217"] = "baskent-kirtasiye",
};

// 1. Ingest: one chunk per clause, title in every chunk (5B's winner: bge-m3 + title + filter)
List<Chunk> chunks = LoadChunks("contracts");
GeneratedEmbeddings<Embedding<float>> chunkVectors = await embedder.GenerateAsync(chunks.Select(c => c.Text));

// 2. The question is the same for every invoice, only the contract changes: embed it once
ReadOnlyMemory<float> question = await embedder.GenerateVectorAsync("How many days after the invoice date is payment due?");

// 3. Invoices with a known right answer
var issue = new DateOnly(2026, 12, 1);
(string Number, string Supplier, string VatId, int DueInDays, string Expected)[] invoices =
[
    ("INV-3001",         "Delta Freight GmbH",      "DE123456789",    30, "ok"),
    ("INV-3002",         "Delta Freight GmbH",      "DE123456789",    14, "review"),
    ("INV-3003",         "Nordic Paper AB",         "SE556677889901", 30, "ok"),
    ("ABC2026000000101", "Anka Temizlik Ltd. Şti.", "1234567890",     30, "ok"),
    ("ABC2026000000102", "Başkent Kırtasiye A.Ş.",  "9876543217",     30, "review"),
    ("ABC2026000000103", "Başkent Kırtasiye A.Ş.",  "9876543217",     45, "ok"),
    ("INV-3004",         "Lumen BV",                "NL123456789B01", 30, "none"),
];

int asExpected = 0;
foreach (var invoice in invoices)
{
    var clock = Stopwatch.StartNew();
    TermCheck check = await CheckPaymentTermAsync(invoice.VatId, issue, issue.AddDays(invoice.DueInDays));
    clock.Stop();

    bool right = check.Verdict == invoice.Expected;
    if (right) asExpected++;

    Console.WriteLine($"{(right ? "✓" : "✗")} {invoice.Number} {invoice.Supplier} · due in {invoice.DueInDays} days → " +
                      $"{check.Verdict} (expected {invoice.Expected}) · {clock.Elapsed.TotalSeconds:F1} s");
    if (check.Given.Length > 0)
        Console.WriteLine($"     clauses given: {string.Join(", ", check.Given)}");
    Console.WriteLine($"     {check.Why}");
}

Console.WriteLine($"\n{asExpected}/{invoices.Length} as expected · {chatModel} · top {top} clauses");

// ---------------------------------------------------------------------------------------------

async Task<TermCheck> CheckPaymentTermAsync(string vatId, DateOnly issued, DateOnly due)
{
    // C# decides: which contract
    if (!contractOf.TryGetValue(vatId, out string? contract))
        return new("none", "no contract on file, nothing to check", []);

    // Search: which clauses, only inside that contract
    List<Chunk> clauses = chunks
        .Select((chunk, j) => (Chunk: chunk, Score: TensorPrimitives.CosineSimilarity(question.Span, chunkVectors[j].Vector.Span)))
        .Where(r => r.Chunk.Id.StartsWith(contract + "#"))
        .OrderByDescending(r => r.Score)
        .Take(top)
        .Select(r => r.Chunk)
        .ToList();
    string[] given = [.. clauses.Select(c => c.Id)];

    // Model: read the term from those clauses
    string context = string.Join("\n\n", clauses.Select(c => $"[{c.Id}]\n{c.Text}"));
    ChatResponse<PaymentTerm> response = await chat.GetResponseAsync<PaymentTerm>(
        [new ChatMessage(ChatRole.System, Instructions), new ChatMessage(ChatRole.User, context)],
        new ChatOptions { Temperature = 0 });

    if (!response.TryGetResult(out PaymentTerm? term) || term.Days is not int days)
        return new("review", "could not read a payment term from the contract", given);

    // C# checks the answer against the source: given clause, exact quote, number in the quote
    string? clauseId = term.ClauseId?.Trim().Trim('[', ']');   // models copy the brackets too
    Chunk? cited = clauses.FirstOrDefault(c => c.Id == clauseId);
    if (cited is null)
        return new("review", $"model cited '{term.ClauseId}', a clause it wasn't given", given);
    if (term.Quote is null || !Flat(cited.Text).Contains(Flat(term.Quote), StringComparison.OrdinalIgnoreCase))
        return new("review", $"quote not found in {cited.Id}: \"{term.Quote}\"", given);
    if (!term.Quote.Contains(days.ToString()))
        return new("review", $"{days} is not in the quote: \"{term.Quote}\"", given);

    // C# decides: compare with the invoice
    int invoiceDays = due.DayNumber - issued.DayNumber;
    return invoiceDays < days
        ? new("review", $"due in {invoiceDays} days, contract says {days} — {cited.Id}: \"{term.Quote}\"", given)
        : new("ok", $"due in {invoiceDays} days ≥ contract {days} — {cited.Id}", given);
}

static string Flat(string text) =>   // same words, any whitespace, no final period
    string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.');

static List<Chunk> LoadChunks(string folder)
{
    List<Chunk> chunks = [];
    foreach (string file in Directory.GetFiles(folder, "*.md").Order())
    {
        string[] lines = File.ReadAllLines(file);
        string title = lines.First(l => l.StartsWith("# ")).TrimStart('#', ' ');
        string document = Path.GetFileNameWithoutExtension(file);
        string? heading = null;
        var body = new List<string>();

        foreach (string line in lines.Append("## end"))
        {
            if (line.StartsWith("## "))
            {
                if (heading is not null)
                    chunks.Add(new Chunk($"{document}#{heading.Split(' ')[0].TrimEnd('.')}",
                                         $"{title}\n{heading}\n{string.Join(" ", body)}"));
                heading = line.TrimStart('#', ' ');
                body.Clear();
            }
            else if (heading is not null && line.Trim().Length > 0)
            {
                body.Add(line.Trim());
            }
        }
    }
    return chunks;
}

partial class Program
{
    const string Instructions = """
        You read clauses from one supplier contract. Each clause starts with its id in [brackets].
        Find the payment term: how many days after the invoice date an invoice must be paid.
        - Days: that number of days, or null if none of the clauses states a payment term.
        - ClauseId: the id of the clause that states it, exactly as written inside the brackets.
        - Quote: copy the sentence that states it word for word, in the contract's own language. Do not translate.
        Use only the clauses given. Delivery times, notice periods and price dates are not payment terms.
        """;
}

record Chunk(string Id, string Text);
record PaymentTerm(int? Days, string? ClauseId, string? Quote);
record TermCheck(string Verdict, string Why, string[] Given);