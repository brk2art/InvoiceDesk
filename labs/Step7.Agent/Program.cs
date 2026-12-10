using System.Text.Json;
using InvoiceDesk.Ai;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage: dotnet run -- [model]   (qwen2.5:7b by default: in step 3, llama3.2 faked its tool calls)
string model = args.FirstOrDefault() ?? "qwen2.5:7b";

List<GoldenCase> cases = Directory.GetFiles("samples", "*.expected.json").Order()
    .Select(path => JsonSerializer.Deserialize<GoldenCase>(File.ReadAllText(path))!)
    .ToList();

// Same data as step 3, with the two "wrong" purchase orders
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
    orders: cases
        .Where(c => c.Invoice.PurchaseOrder is not null)
        .Select(c => new PurchaseOrder(c.Invoice.PurchaseOrder!, c.Invoice.SupplierVatId, c.Invoice.Net,
                                       c.Invoice.Currency, FullyInvoiced: false))
        .Select(o => o.Number switch
        {
            "PO-76" => o with { FullyInvoiced = true },
            "PO-79" => o with { NetAmount = Math.Round(o.NetAmount * 0.8m, 2) },
            _ => o,
        }));

List<MatchResult> processed = cases.Select(c => InvoiceMatching.Match(c.Invoice, data)).ToList();

// No UseFunctionInvocation here: the agent adds the tool loop itself. The logger sits inside it.
var http = new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) };
IChatClient chat = new ChatClientBuilder(new OllamaApiClient(http, model))
    .Use(inner => new ToolLogger(inner))
    .Build();

// Same instructions and tools as the step 3 assistant, now as an agent
IReadOnlyList<AITool> tools = new ReviewAssistant(chat, processed, data).Tools;
AIAgent agent = new ChatClientAgent(chat, instructions: ReviewAssistant.Instructions, name: "InvoiceReviewer", tools: [.. tools]);

// 1. A conversation: questions 2 and 3 only make sense if the agent remembers question 1
string[] conversation =
[
    "Which invoices from Anka Temizlik need review? List their numbers.",
    "Why does the second one need review?",
    "Is its supplier in our supplier list?",
];

AgentSession session = await agent.CreateSessionAsync();
foreach (string question in conversation)
{
    Console.WriteLine($"\n> {question}");
    var response = await agent.RunAsync(question, session);
    Console.WriteLine($"  {response.Text}");
}

// 2. The same follow-up in a NEW session: no history, so "the second one" means nothing
Console.WriteLine("\n--- the same follow-up in a new session ---");
AgentSession fresh = await agent.CreateSessionAsync();
Console.WriteLine($"\n> {conversation[1]}");
Console.WriteLine($"  {(await agent.RunAsync(conversation[1], fresh)).Text}");

// 3. Save the first session and look inside: it's the message list
JsonElement saved = await agent.SerializeSessionAsync(session);
Directory.CreateDirectory("checkpoints");
File.WriteAllText("checkpoints/session.json", JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("\nsaved the first session to checkpoints/session.json — open it");

// Inside the agent's tool loop: prints each tool the model asks for
sealed class ToolLogger(IChatClient inner) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ChatResponse response = await base.GetResponseAsync(messages, options, cancellationToken);
        foreach (FunctionCallContent call in response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>())
            Console.WriteLine($"  model asks: {call.Name}({JsonSerializer.Serialize(call.Arguments)})");
        return response;
    }
}
