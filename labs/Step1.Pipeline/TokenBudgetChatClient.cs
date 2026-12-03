using Microsoft.Extensions.AI;
using Microsoft.ML.Tokenizers;

public sealed class TokenBudgetChatClient(IChatClient inner, int maxInputTokens) : DelegatingChatClient(inner)
{
    // GPT-4o's tokenizer as an estimate: llama3.2 counts a little differently (step 0)
    private static readonly Tokenizer Tokenizer = TiktokenTokenizer.CreateForModel("gpt-4o");

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        int estimate = messages.Sum(m => Tokenizer.CountTokens(m.Text));
        Console.WriteLine($"   budget: ~{estimate} input tokens, limit {maxInputTokens}");
        
        if (estimate > maxInputTokens)
            throw new InvalidOperationException($"~{estimate} input tokens is over the budget of {maxInputTokens}.");

        return await base.GetResponseAsync(messages, options, cancellationToken);
    }
}