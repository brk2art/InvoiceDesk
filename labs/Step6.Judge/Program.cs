using CommunityToolkit.VectorData.InMemory;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Microsoft.Extensions.VectorData;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage: dotnet run -- [--model llama3.2] [--judge qwen2.5:7b]
string answerModel = args.SkipWhile(a => a != "--model").Skip(1).FirstOrDefault() ?? "llama3.2";
string judgeModel = args.SkipWhile(a => a != "--judge").Skip(1).FirstOrDefault() ?? "qwen2.5:7b";

const string AnswerInstructions = """
    Answer the question using only the contract clauses given.
    One or two sentences, in the language of the question.
    If the clauses don't answer it, say so.
    """;

// Questions, the contract to search, a reference answer (written from the contracts), key facts that must appear
Case[] cases =
[
    new("What are the payment terms with Delta Freight?", "delta-freight",
        "Invoices are payable within 30 days of the invoice date; late payments bear interest at 5% above the ECB base rate.", ["30"]),
    new("How much does Delta Freight charge for waiting time?", "delta-freight",
        "EUR 55.00 per started hour of waiting, after the first free hour.", ["55"]),
    new("What penalty applies if Nordic Paper delivers late?", "nordic-paper",
        "2% of the order value for each working day of delay, up to 10%.", ["2%", "10%"]),
    new("Anka Temizlik ile ödeme vadesi kaç gün?", "anka-temizlik",
        "Faturalar, fatura tarihinden itibaren 30 gün içinde ödenir.", ["30"]),
    new("What are the payment terms with Başkent Kırtasiye?", "baskent-kirtasiye",
        "Invoices are payable within 45 days of the invoice date; shorter payment terms are not accepted.", ["45"]),
    new("Is there a late delivery penalty in the Başkent Kırtasiye contract?", "baskent-kirtasiye",
        "Yes: 1% of the order value for each working day of delay, at most 5% of the order value.", ["1%", "5%"]),
    // PLANTED: the same question, but we search the WRONG contract (Nordic's)
    new("Is there a late delivery penalty in the Başkent Kırtasiye contract?", "nordic-paper",
        "Yes: 1% of the order value for each working day of delay, at most 5% of the order value.", ["1%", "5%"]),
];

// Three phases, one model each, so Ollama doesn't swap models back and forth

// 1. Retrieve (bge-m3): top 3 clauses from the contract each case searches
IEmbeddingGenerator<string, Embedding<float>> embedder = new OllamaApiClient(Ollama(), "bge-m3");
var store = new InMemoryVectorStore(new() { EmbeddingGenerator = embedder });
var clauses = store.GetCollection<string, ContractClause>("clauses");
await clauses.EnsureCollectionExistsAsync();
await clauses.UpsertAsync(LoadClauses("contracts"));

List<string> contexts = [];
foreach (Case c in cases)
{
    List<string> found = [];
    var options = new VectorSearchOptions<ContractClause> { Filter = r => r.Contract == c.SearchIn };
    await foreach (var r in clauses.SearchAsync(c.Question, top: 3, options))
        found.Add(r.Record.Text);
    contexts.Add(string.Join("\n\n", found));
}

// 2. Answer (the model under test)
IChatClient answerer = new OllamaApiClient(Ollama(), answerModel);
List<List<ChatMessage>> conversations = [];
List<ChatResponse> answers = [];
for (int i = 0; i < cases.Length; i++)
{
    List<ChatMessage> messages =
    [
        new(ChatRole.System, AnswerInstructions),
        new(ChatRole.User, $"Contract clauses:\n{contexts[i]}\n\nQuestion: {cases[i].Question}"),
    ];
    conversations.Add(messages);
    answers.Add(await answerer.GetResponseAsync(messages, new ChatOptions { Temperature = 0 }));
}

// 3. Judge (a second model scores each answer 1–5)
var judge = new ChatConfiguration(new OllamaApiClient(Ollama(), judgeModel));
IEvaluator grounded = new GroundednessEvaluator();
IEvaluator equivalent = new EquivalenceEvaluator();

for (int i = 0; i < cases.Length; i++)
{
    Case c = cases[i];
    string answer = answers[i].Text;
    bool keysOk = c.Keys.All(k => answer.Replace(" ", "").Contains(k));   // plain C#: "2 %" and "2%" count the same

    EvaluationResult g = await grounded.EvaluateAsync(conversations[i], answers[i], judge,
        [new GroundednessEvaluatorContext(contexts[i])]);
    EvaluationResult e = await equivalent.EvaluateAsync(conversations[i], answers[i], judge,
        [new EquivalenceEvaluatorContext(c.Truth)]);

    NumericMetric groundedness = g.Get<NumericMetric>(GroundednessEvaluator.GroundednessMetricName);
    NumericMetric equivalence = e.Get<NumericMetric>(EquivalenceEvaluator.EquivalenceMetricName);

    Console.WriteLine($"{(keysOk ? "✓" : "✗")} keys · grounded {Show(groundedness)} · equivalent {Show(equivalence)} · " +
                      $"{(i == cases.Length - 1 ? "[PLANTED] " : "")}{c.Question}");
    Console.WriteLine($"     answer: {answer.ReplaceLineEndings(" ")}");
    if (!keysOk)
        Console.WriteLine($"     judge says: {equivalence.Reason}");
}

// ---------------------------------------------------------------------------------------------

static HttpClient Ollama() => new() { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) };

static string Show(NumericMetric m) =>
    m.Value is double v ? $"{v:0}/5" : $"? ({string.Join(" | ", m.Diagnostics?.Select(d => d.Message) ?? [])})";

static List<ContractClause> LoadClauses(string folder)
{
    List<ContractClause> result = [];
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
                    result.Add(new ContractClause
                    {
                        Id = $"{document}#{heading.Split(' ')[0].TrimEnd('.')}",
                        Contract = document,
                        Text = $"{title}\n{heading}\n{string.Join(" ", body)}",
                    });
                heading = line.TrimStart('#', ' ');
                body.Clear();
            }
            else if (heading is not null && line.Trim().Length > 0)
            {
                body.Add(line.Trim());
            }
        }
    }
    return result;
}

record Case(string Question, string SearchIn, string Truth, string[] Keys);

class ContractClause
{
    [VectorStoreKey] public required string Id { get; set; }
    [VectorStoreData(IsIndexed = true)] public required string Contract { get; set; }
    [VectorStoreData] public required string Text { get; set; }
    [VectorStoreVector(1024, DistanceFunction = DistanceFunction.CosineSimilarity)]
    public string Embedding => Text;
}