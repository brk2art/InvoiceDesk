using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;
string model = args.FirstOrDefault() ?? "qwen2.5:7b";

// Start our MCP server as a child process and talk to it over stdin/stdout
var transport = new StdioClientTransport(new StdioClientTransportOptions
{
    Name = "InvoiceDesk",
    Command = "dotnet",
    Arguments = ["run", "--no-build", "--project", "src/InvoiceDesk.Mcp", "--", "--samples", Path.GetFullPath("samples")],
});
await using McpClient mcp = await McpClient.CreateAsync(transport);

// The tools arrive over MCP, with their names and descriptions
IList<McpClientTool> tools = await mcp.ListToolsAsync();
Console.WriteLine("Tools from the MCP server:");
foreach (McpClientTool tool in tools)
    Console.WriteLine($"  {tool.Name}: {tool.Description}");

var http = new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) };
IChatClient chat = new ChatClientBuilder(new OllamaApiClient(http, model))
    .UseFunctionInvocation()
    .Use(inner => new ToolLogger(inner))
    .Build();

// A generic prompt: everything invoice-specific comes from the tools' descriptions
const string Instructions = "Use the tools to answer. Never guess data a tool can give you. Answer in two or three sentences.";

string[] questions =
[
    "Why was INV-2044 flagged?",
    "Is invoice ABC2026000000018 from a supplier we know?",
];

foreach (string question in questions)
{
    Console.WriteLine($"\n> {question}");
    ChatResponse response = await chat.GetResponseAsync(
        [new(ChatRole.System, Instructions), new(ChatRole.User, question)],
        new ChatOptions { Tools = [.. tools], Temperature = 0 });
    Console.WriteLine($"  {response.Text}");
}

// Inside the tool loop: prints each tool the model asks for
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