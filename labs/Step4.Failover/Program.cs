using System.Diagnostics;
using Microsoft.Extensions.AI;
using OllamaSharp;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// Usage: dotnet run -- [--hand]   (no argument: the library's OrderedFailoverChatClient)
bool byHand = args.Contains("--hand");
Console.WriteLine(byHand ? "Mode: my FirstThatWorks" : "Mode: OrderedFailoverChatClient");

// Scenario 1: the primary server is down (nothing listens on port 11999)
IChatClient down = Logged("primary (down)", Ollama("http://localhost:11999", "llama3.2", TimeSpan.FromMinutes(1)));

// Scenario 2: the primary is too slow: qwen2.5:7b with a 3-second timeout. Too slow is a failure too.
IChatClient slow = Logged("primary (slow)", Ollama("http://localhost:11434", "qwen2.5:7b", TimeSpan.FromSeconds(3)));

IChatClient backup = Logged("backup", Ollama("http://localhost:11434", "llama3.2", TimeSpan.FromMinutes(1)));

await Run("Primary server down", Failover(down, backup));
await Run("Primary too slow", Failover(slow, backup));

IChatClient Failover(IChatClient primary, IChatClient secondary)
{
    if (byHand) return new FirstThatWorks([primary, secondary]);

#pragma warning disable MEAI001   // experimental: an explicit opt-in
    return new OrderedFailoverChatClient([primary, secondary]);
#pragma warning restore MEAI001
}

static async Task Run(string scenario, IChatClient client)
{
    Console.WriteLine($"\n=== {scenario}");
    var watch = Stopwatch.StartNew();
    ChatResponse response = await client.GetResponseAsync("In one sentence: what is a purchase order?");
    Console.WriteLine($"  answer after {watch.ElapsedMilliseconds} ms: {response.Text}");
}

static IChatClient Ollama(string url, string model, TimeSpan timeout) =>
    new OllamaApiClient(new HttpClient { BaseAddress = new Uri(url), Timeout = timeout }, model);

static IChatClient Logged(string name, IChatClient inner) => new AttemptLogger(name, inner);

// Every attempt and every failure is visible: a silent failover hides an outage
sealed class AttemptLogger(string name, IChatClient inner) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Console.WriteLine($"  → trying {name}");
        var watch = Stopwatch.StartNew();
        try
        {
            return await base.GetResponseAsync(messages, options, cancellationToken);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  ✗ {name} failed after {watch.ElapsedMilliseconds} ms: {ex.GetType().Name}");
            throw;
        }
    }
}

// Failover by hand: try each client in order. A failure moves to the next one; a cancellation by the caller doesn't.
sealed class FirstThatWorks(IReadOnlyList<IChatClient> clients) : IChatClient
{
    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        List<ChatMessage> history = [.. messages];   // enumerate once: I may send it more than once

        for (int i = 0; ; i++)
        {
            try
            {
                return await clients[i].GetResponseAsync(history, options, cancellationToken);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested && i < clients.Count - 1)
            {
                // The caller didn't cancel, and there's another client: try it.
                // On the last client the filter is false, so its exception goes to the caller.
            }
        }
    }

    // Streaming is the hard part: once text has reached the caller, switching would mix two answers.
    // My version doesn't attempt it. The library tracks "output committed" for exactly this.
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        clients[0].GetStreamingResponseAsync(messages, options, cancellationToken);

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}