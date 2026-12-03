using Microsoft.Extensions.AI;
using OllamaSharp;
using Microsoft.ML.Tokenizers;

Console.OutputEncoding = System.Text.Encoding.UTF8;

//The contract (IEmbeddingGenerator) and the provider behind it (Ollama on your machine)
IEmbeddingGenerator<string, Embedding<float>> embedder =
	new OllamaApiClient(new Uri("http://localhost:11434"), "nomic-embed-text");

string[] sentences =
[
    "Payment due in 30 days",
    "Pay within thirty days",
    "Invoice total is 1,240 euros",
    "The amount to pay is 1240 EUR",
    "VAT rate is 20 percent",
    "Tax of twenty percent applies",
    "The truck left Ankara at 6am",
    "The driver is stuck in traffic",
    "Ödeme 30 gün içinde yapılmalı",
];

// One call for all eight sentences
GeneratedEmbeddings<Embedding<float>> embeddings = await embedder.GenerateAsync(sentences);
Console.WriteLine($"Each sentence became {embeddings[0].Vector.Length} numbers.\n");

//Every sentence against every other one, measured with YOUR Cosine
for (int i = 0; i < sentences.Length; i++)
{
    Console.Write($"{i + 1}  ");
    for (int j = 0; j < sentences.Length; j++)
    {
        float score = Cosine(embeddings[i].Vector.Span, embeddings[j].Vector.Span);
        Console.Write($"{score,6:F2}");
    }
    Console.WriteLine($"   {sentences[i]}");
}

Console.WriteLine("\nTokens (GPT-4o's tokenizer):");
Tokenizer tokenizer = TiktokenTokenizer.CreateForModel("gpt-4o");

string[] lines =
[
    "Payment is due within 30 days of the invoice date.",
    "Ödeme, fatura tarihinden itibaren 30 gün içinde yapılmalıdır.",
    "Die Zahlung ist innerhalb von 30 Tagen ab Rechnungsdatum fällig.",
];

foreach (string line in lines)
{
    int tokens = tokenizer.CountTokens(line);
    Console.WriteLine($"{line.Length,3} chars  {tokens,3} tokens  {(double)line.Length / tokens,4:F1} chars/token   {line}");
}

// See the places the Turkish sentence is cut into
IReadOnlyList<int> ids = tokenizer.EncodeToIds(lines[1]);
Console.WriteLine(string.Join(" | ", ids.Select(id => tokenizer.Decode([id]))));

static float Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
{
    float dot = 0, lengthA = 0, lengthB = 0;

	for (int i = 0; i < a.Length; i++)
	{
		dot += a[i] * b[i]; // multiply pair by pair, add up
		lengthA += a[i] * a[i]; // squared length of a, built up as we go
		lengthB += b[i] * b[i]; // squared length of b
	}

	return dot / (MathF.Sqrt(lengthA) * MathF.Sqrt(lengthB));
}
