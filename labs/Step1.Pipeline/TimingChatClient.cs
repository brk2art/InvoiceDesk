using Microsoft.Extensions.AI;
using System.Diagnostics;
public sealed class TimingChatClient(IChatClient inner, string name) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Console.WriteLine($"→ {name}: request in");
        var watch = Stopwatch.StartNew();

        ChatResponse response = await base.GetResponseAsync(messages, options, cancellationToken);

        Console.WriteLine($"← {name}: response out after {watch.ElapsedMilliseconds} ms");
        return response;
    }
}