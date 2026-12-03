using Microsoft.Extensions.AI;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// The contract (IChatClient) and the provider behind it
IChatClient client = new OllamaApiClient(new Uri("http://localhost:11434"), "llama3.2");

string invoiceText = """
    INVOICE INV-2041
    Supplier: Nordic Paper AB, VAT SE556677889901
    Date: 2026-11-28   Due: 2026-12-28
    2 x Copy paper A4, 500 sheets   @ 4.50   = 9.00
    1 x Toner cartridge              @ 89.00  = 89.00
    Net 98.00   VAT 25% 24.50   Total 122.50 EUR
    """;

ChatResponse response = await client.GetResponseAsync(
    $"Summarize this invoice in one line:\n{invoiceText}",
    new ChatOptions { Temperature = 0 });

Console.WriteLine($"Answer: {response.Text}");
Console.WriteLine($"Input tokens: {response.Usage?.InputTokenCount}, output tokens: {response.Usage?.OutputTokenCount}");
Console.WriteLine($"Finish reason: {response.FinishReason}, model: {response.ModelId}");

Console.WriteLine("\nStreaming:");

await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
    $"Summarize this invoice in one line:\n{invoiceText}",
    new ChatOptions { Temperature = 0 }))
{
    Console.Write(update.Text);
}

Console.WriteLine();