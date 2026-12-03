using Microsoft.Extensions.AI;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;

IChatClient provider = new OllamaApiClient(new Uri("http://localhost:11434"), "llama3.2");

string invoiceText = """
    INVOICE INV-2041
    Supplier: Nordic Paper AB, VAT SE556677889901
    Date: 2026-11-28   Due: 2026-12-28
    2 x Copy paper A4, 500 sheets   @ 4.50   = 9.00
    1 x Toner cartridge              @ 89.00  = 89.00
    Net 98.00   VAT 25% 24.50   Total 122.50 EUR
    """;
string prompt = $"Summarize this invoice in one line:\n{invoiceText}";

// 1. A budget too small for this invoice
await Run(limit: 50);

// 2. A budget big enough
await Run(limit: 4000);

async Task Run(int limit)
{
    Console.WriteLine($"\n=== Budget {limit} ===");

    IChatClient client = new ChatClientBuilder(provider)
        .Use(inner => new TimingChatClient(inner, "timing"))
        .Use(inner => new TokenBudgetChatClient(inner, limit))
        .Build();

    try
    {
        ChatResponse response = await client.GetResponseAsync(prompt);
        Console.WriteLine($"Answer: {response.Text}");
    }
    catch (InvalidOperationException ex)
    {
        Console.WriteLine($"Refused: {ex.Message}");
    }
}