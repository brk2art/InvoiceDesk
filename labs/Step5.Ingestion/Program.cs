using System.Text.RegularExpressions;
using CommunityToolkit.VectorData.InMemory;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.VectorData;
using Microsoft.ML.Tokenizers;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;

IEmbeddingGenerator<string, Embedding<float>> embedder =
    new OllamaApiClient(new Uri("http://localhost:11434"), "bge-m3");

// read → chunk → embed → store
using var store = new InMemoryVectorStore(new() { EmbeddingGenerator = embedder });
using var writer = new VectorStoreWriter<string>(store, dimensionCount: 1024);
var chunker = new HeaderChunker(new IngestionChunkerOptions(TiktokenTokenizer.CreateForModel("gpt-4o")));
using var pipeline = new IngestionPipeline<string>(new MarkdownReader(), chunker, writer);

await foreach (IngestionResult result in pipeline.ProcessAsync(new DirectoryInfo("contracts"), "*.md"))
    if (!result.Succeeded) Console.WriteLine($"✗ {result.DocumentId}: {result.Exception?.Message}");

// The pipeline's collection: records are dictionaries (key, content, embedding, context, documentid)
var chunks = writer.VectorStoreCollection;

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
    var options = new VectorSearchOptions<Dictionary<string, object?>>
    {
        Filter = r => ((string)r["documentid"]!).EndsWith(contract + ".md")   // filter by contract, as in 5B
    };

    List<(string Id, double Score)> top3 = [];
    await foreach (var result in chunks.SearchAsync(question, top: 3, options))
        top3.Add((ClauseId(result.Record), result.Score ?? 0));

    int rank = top3.FindIndex(r => r.Id == expected) + 1;   // 0 = not in the top 3
    if (rank == 1) hit1++;
    if (rank is >= 1 and <= 3) hit3++;

    Console.WriteLine($"{(rank == 1 ? "✓" : rank > 0 ? "~" : "✗")} [{group}] {question}");
    Console.WriteLine("     top 3: " + string.Join(", ", top3.Select(r => $"{r.Id} {r.Score:F2}")));
}

Console.WriteLine($"\nhit@1 {hit1}/{questions.Length}   hit@3 {hit3}/{questions.Length}   (by hand in 5B: 9/10, 10/10)");

// "…/delta-freight.md" + "## 4. Payment terms" → "delta-freight#4"
static string ClauseId(Dictionary<string, object?> record) =>
    $"{Path.GetFileNameWithoutExtension((string)record["documentid"]!)}#" +
    Regex.Match((string)record["content"]!, @"## (\d+)\.").Groups[1].Value;