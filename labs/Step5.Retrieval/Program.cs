using System.Numerics.Tensors;
using Microsoft.Extensions.AI;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage: dotnet run -- [--model nomic-embed-text] [--title] [--prefix]
string model = args.SkipWhile(a => a != "--model").Skip(1).FirstOrDefault() ?? "nomic-embed-text";
bool withTitle = args.Contains("--title");     // put the contract's title into every chunk
bool withPrefix = args.Contains("--prefix");   // nomic-embed-text's task prefixes

IEmbeddingGenerator<string, Embedding<float>> embedder =
    new OllamaApiClient(new Uri("http://localhost:11434"), model);

// 1. Chunk: one chunk per clause ("## 4. Payment terms" and its text)
List<Chunk> chunks = [];
foreach (string file in Directory.GetFiles("contracts", "*.md").Order())
{
    string[] lines = File.ReadAllLines(file);
    string title = lines.First(l => l.StartsWith("# ")).TrimStart('#', ' ');
    string document = Path.GetFileNameWithoutExtension(file);

    string? heading = null;
    var body = new List<string>();

    foreach (string line in lines.Append("## end"))   // a last heading, so the last clause is saved too
    {
        if (line.StartsWith("## "))
        {
            if (heading is not null)
            {
                string number = heading.Split(' ')[0].TrimEnd('.');   // "4. Payment terms" → "4"
                string text = $"{heading}\n{string.Join(" ", body)}";
                chunks.Add(new Chunk($"{document}#{number}", withTitle ? $"{title}\n{text}" : text));
            }
            heading = line.TrimStart('#', ' ');
            body.Clear();
        }
        else if (heading is not null && line.Trim().Length > 0)
        {
            body.Add(line.Trim());
        }
    }
}

// 2. Embed every chunk once (ingestion)
string documentPrefix = withPrefix ? "search_document: " : "";
string queryPrefix = withPrefix ? "search_query: " : "";

GeneratedEmbeddings<Embedding<float>> chunkVectors =
    await embedder.GenerateAsync(chunks.Select(c => documentPrefix + c.Text));

// 3. Questions with a known right clause: English → English, Turkish → Turkish, English → Turkish
(string Question, string Expected, string Group)[] questions =
[
    ("What are the payment terms with Delta Freight?",                          "delta-freight#4",     "EN→EN"),
    ("How much does Delta Freight charge for waiting time?",                    "delta-freight#3",     "EN→EN"),
    ("What penalty applies if Nordic Paper delivers late?",                     "nordic-paper#6",      "EN→EN"),
    ("Can we terminate the Nordic Paper agreement, and with how much notice?",  "nordic-paper#7",      "EN→EN"),
    ("Who pays the insurance for Delta Freight shipments?",                     "delta-freight#5",     "EN→EN"),
    ("Anka Temizlik ile ödeme vadesi kaç gün?",                                 "anka-temizlik#4",     "TR→TR"),
    ("Anka Temizlik faturalarında KDV tevkifatı oranı nedir?",                  "anka-temizlik#5",     "TR→TR"),
    ("Başkent Kırtasiye teslimatı kaç gün içinde yapmalı?",                     "baskent-kirtasiye#5", "TR→TR"),
    ("What are the payment terms with Başkent Kırtasiye?",                      "baskent-kirtasiye#4", "EN→TR"),
    ("Is there a late delivery penalty in the Başkent Kırtasiye contract?",     "baskent-kirtasiye#6", "EN→TR"),
];

GeneratedEmbeddings<Embedding<float>> questionVectors =
    await embedder.GenerateAsync(questions.Select(q => queryPrefix + q.Question));

// 4. Rank every chunk for every question, and check where the right clause landed
int hit1 = 0, hit3 = 0;
var groups = new Dictionary<string, (int Hit1, int Count)>();

for (int i = 0; i < questions.Length; i++)
{
    var (question, expected, group) = questions[i];

    var ranked = chunks
        .Select((chunk, j) => (chunk.Id, Score: TensorPrimitives.CosineSimilarity(
            questionVectors[i].Vector.Span, chunkVectors[j].Vector.Span)))
        .OrderByDescending(r => r.Score)
        .ToList();

    int rank = ranked.FindIndex(r => r.Id == expected) + 1;   // 1 = ranked first
    if (rank == 1) hit1++;
    if (rank <= 3) hit3++;

    groups.TryGetValue(group, out var stats);
    groups[group] = (stats.Hit1 + (rank == 1 ? 1 : 0), stats.Count + 1);

    Console.WriteLine($"{(rank == 1 ? "✓" : rank <= 3 ? "~" : "✗")} [{group}] {question}");
    Console.WriteLine($"     right clause {expected} at rank {rank}; top 3: " +
                      string.Join(", ", ranked.Take(3).Select(r => $"{r.Id} {r.Score:F2}")));
}

Console.WriteLine($"\n{chunks.Count} chunks · {model}{(withTitle ? " · title in every chunk" : "")}{(withPrefix ? " · prefixes" : "")}");
Console.WriteLine($"hit@1 {hit1}/{questions.Length}   hit@3 {hit3}/{questions.Length}");
foreach (var (group, stats) in groups)
    Console.WriteLine($"  {group}: hit@1 {stats.Hit1}/{stats.Count}");

record Chunk(string Id, string Text);