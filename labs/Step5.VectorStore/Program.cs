using CommunityToolkit.VectorData.InMemory;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;

IEmbeddingGenerator<string, Embedding<float>> embedder =
    new OllamaApiClient(new Uri("http://localhost:11434"), "bge-m3");

// The store embeds by itself: give it the generator once
var store = new InMemoryVectorStore(new() { EmbeddingGenerator = embedder });
VectorStoreCollection<string, ContractClause> clauses = store.GetCollection<string, ContractClause>("clauses");
await clauses.EnsureCollectionExistsAsync();

// Ingest: same chunks as before; the store calls bge-m3 for every clause
await clauses.UpsertAsync(LoadClauses("contracts"));

(string Question, string Contract, string Clause, string Group)[] questions =
[
    ("What are the payment terms with Delta Freight?",                          "delta-freight",     "4", "EN→EN"),
    ("How much does Delta Freight charge for waiting time?",                    "delta-freight",     "3", "EN→EN"),
    ("What penalty applies if Nordic Paper delivers late?",                     "nordic-paper",      "6", "EN→EN"),
    ("Can we terminate the Nordic Paper agreement, and with how much notice?",  "nordic-paper",      "7", "EN→EN"),
    ("Who pays the insurance for Delta Freight shipments?",                     "delta-freight",     "5", "EN→EN"),
    ("Anka Temizlik ile ödeme vadesi kaç gün?",                                 "anka-temizlik",     "4", "TR→TR"),
    ("Anka Temizlik faturalarında KDV tevkifatı oranı nedir?",                  "anka-temizlik",     "5", "TR→TR"),
    ("Başkent Kırtasiye teslimatı kaç gün içinde yapmalı?",                     "baskent-kirtasiye", "5", "TR→TR"),
    ("What are the payment terms with Başkent Kırtasiye?",                      "baskent-kirtasiye", "4", "EN→TR"),
    ("Is there a late delivery penalty in the Başkent Kırtasiye contract?",     "baskent-kirtasiye", "6", "EN→TR"),
];

int hit1 = 0, hit3 = 0;
foreach (var (question, contract, clause, group) in questions)
{
    string expected = $"{contract}#{clause}";

    // Search: the store embeds the question, filters by contract, ranks, takes 3
    var options = new VectorSearchOptions<ContractClause> { Filter = c => c.Contract == contract };
    List<VectorSearchResult<ContractClause>> top3 = [];
    await foreach (var result in clauses.SearchAsync(question, top: 3, options))
        top3.Add(result);

    int rank = top3.FindIndex(r => r.Record.Id == expected) + 1;   // 0 = not in the top 3
    if (rank == 1) hit1++;
    if (rank is >= 1 and <= 3) hit3++;

    Console.WriteLine($"{(rank == 1 ? "✓" : rank > 0 ? "~" : "✗")} [{group}] {question}");
    Console.WriteLine("     top 3: " + string.Join(", ", top3.Select(r => $"{r.Record.Id} {r.Score:F2}")));
}

Console.WriteLine($"\nhit@1 {hit1}/{questions.Length}   hit@3 {hit3}/{questions.Length}   (by hand in 5B: 9/10, 10/10)");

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

class ContractClause
{
    [VectorStoreKey]
    public required string Id { get; set; }

    [VectorStoreData(IsIndexed = true)]   // indexed, so we can filter on it
    public required string Contract { get; set; }

    [VectorStoreData]
    public required string Text { get; set; }

    [VectorStoreVector(1024, DistanceFunction = DistanceFunction.CosineSimilarity)]
    public string Embedding => Text; // a string: the store embeds it for us
}