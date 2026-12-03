using System.Net.Http.Json;
using System.Text.Json;

Console.OutputEncoding = System.Text.Encoding.UTF8;

using var http = new HttpClient { BaseAddress = new Uri("http://localhost:11434/") };

string invoiceText = """
    INVOICE INV-2041
    Supplier: Nordic Paper AB, VAT SE556677889901
    Date: 2026-11-28   Due: 2026-12-28
    2 x Copy paper A4, 500 sheets   @ 4.50   = 9.00
    1 x Toner cartridge              @ 89.00  = 89.00
    Net 98.00   VAT 25% 24.50   Total 122.50 EUR
    """;

// The request body: which model, and the conversation so far
var request = new
{
    model = "llama3.2",
    messages = new[]
    {
        new { role = "user", content = $"Summarize this invoice in one line:\n{invoiceText}" }
    },
    stream = false,
    temperature = 0
};

HttpResponseMessage response = await http.PostAsJsonAsync("v1/chat/completions", request);
string json = await response.Content.ReadAsStringAsync();

// Print the raw answer, indented so you can read it
using JsonDocument doc = JsonDocument.Parse(json);
Console.WriteLine(JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true }));

JsonElement root = doc.RootElement;

JsonElement choice = root.GetProperty("choices")[0];

string? answerText = choice.GetProperty("message")
                        .GetProperty("content")
                        .GetString();

Console.WriteLine($"Answer:{answerText}");

JsonElement usage = root.GetProperty("usage");

int inputTokens = usage.GetProperty("prompt_tokens").GetInt32();
int outputTokens = usage.GetProperty("completion_tokens").GetInt32();

Console.WriteLine($"Input Token Count : {inputTokens}, output token count : {outputTokens}");

string? finishReason = choice.GetProperty("finish_reason").GetString();

string? model = root.GetProperty("model").GetString();

Console.WriteLine($"Finish reason : {finishReason}, model : {model}");

