using System.Text.Json;
using InvoiceDesk.Core;
using Microsoft.Extensions.AI;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;

IChatClient client = new OllamaApiClient(new Uri("http://localhost:11434"), "llama3.2");

// Our own data: the same suppliers as the golden set, and a few purchase orders
var data = new MasterData(
    suppliers:
    [
        new("DE123456789", "Delta Freight GmbH", "DE"),
        new("NL123456789B01", "Lumen Office BV", "NL"),
        new("SE556677889901", "Nordic Paper AB", "SE"),
        new("1234567890", "Anka Temizlik Ltd. Şti.", "TR"),
        new("9876543217", "Başkent Kırtasiye A.Ş.", "TR"),
        new("1111111114", "Ege Güvenlik Hizmetleri A.Ş.", "TR"),
    ],
    orders:
    [
        new("PO-71", "DE123456789", 3000.00m, "EUR", FullyInvoiced: false),
        new("PO-72", "NL123456789B01", 500.00m, "EUR", FullyInvoiced: false),
        new("PO-74", "DE123456789", 4500.00m, "EUR", FullyInvoiced: true),
    ]);

// The tools: ordinary C# methods. The model sees only their name, description and parameters.
List<AIFunction> tools =
[
    AIFunctionFactory.Create(FindSupplier, "find_supplier",
        "Finds a supplier in our supplier list by VAT number or Turkish VKN."),
    AIFunctionFactory.Create(FindPurchaseOrder, "find_purchase_order", 
        "Finds a purchase order by its number, for example PO-71.")
];

await Ask("Is the supplier with VAT number SE556677889901 in our list? What is its official name?");
await Ask("Invoice INV-2044 refers to purchase order PO-74. Does that order exist, which supplier is it for, and is it already fully invoiced?");
await Ask("Who is the supplier with VKN 1234567891?");

async Task Ask(string question)
{
    Console.WriteLine($"\n=== {question}");

    List<ChatMessage> messages =
    [
        new(ChatRole.System, "You answer a reviewer's questions about invoices. Use the tools to look things up. " +
                             "Never guess data a tool can give you. If a tool returns null, say it wasn't found."),
        new(ChatRole.User, question)
    ];
    var options = new ChatOptions { Tools = [.. tools], Temperature = 0 };

    for (int round = 1; round <= 3; round++)   // my own safety rule: at most 3 rounds
    {
        ChatResponse response = await client.GetResponseAsync(messages, options);
        messages.AddRange(response.Messages);

        List<FunctionCallContent> calls = response.Messages
            .SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();

        if(calls.Count == 0)        // no requests: this is the final answer
        {
            Console.WriteLine($"  answer (round {round}): {response.Text}");
            return;
        }

        foreach (FunctionCallContent call in calls)
        {
            Console.WriteLine($"  round {round} · model asks: {call.Name}({JsonSerializer.Serialize(call.Arguments)})");

            // Only tools WE gave it can run. An unknown name gets an error back, never an exception.
            AIFunction? tool = tools.FirstOrDefault(t => t.Name == call.Name);
            object? result = tool is null
                 ? $"Error: there is no tool called {call.Name}."
                 : await tool.InvokeAsync(new AIFunctionArguments(call.Arguments));

            Console.WriteLine($"            my code ran it → {JsonSerializer.Serialize(result)}");
            messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, result)]));
        }
    }

    Console.WriteLine("  stopped: no answer after 3 rounds");
}

// A tool's answer is the model's next instruction: say WHAT went wrong, never just null
object FindSupplier(string vatId)
{
    string id = MasterData.Normalize(vatId);

    if (!id.Any(char.IsDigit))
        return new { found = false, problem = $"'{vatId}' is not a VAT number or VKN. Find the real number first, for example from the purchase order." };

    if (id.Length == 10 && id.All(char.IsAsciiDigit) && !TurkishTax.IsValidVkn(id))
        return new { found = false, problem = $"{vatId} is not a valid VKN: the check digit doesn't match, so it is probably a typo." };

    if (data.FindSupplier(id) is { } supplier)
        return new { found = true, supplier };

    return new { found = false, problem = $"{vatId} is not in our supplier list." };
}

object FindPurchaseOrder(string number)
{
    if (data.FindPurchaseOrder(number) is { } order)
        return new { found = true, order };

    return new { found = false, problem = $"Purchase order {number} doesn't exist." };
}