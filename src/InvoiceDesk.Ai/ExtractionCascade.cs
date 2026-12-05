using System.Diagnostics;
using InvoiceDesk.Core;

namespace InvoiceDesk.Ai;

public sealed record CascadeResult(Extraction Final, CheckResult Verdict, string Route, string Why);

// Try the fast model first. Ask the strong model only when C# isn't satisfied with the fast reading.
public sealed class ExtractionCascade(InvoiceExtractor fast, InvoiceExtractor strong, MasterData data)
{
    // One invoice: fast, then strong if needed. On a small GPU that can mean two model swaps per invoice.
    public async Task<CascadeResult> ExtractAsync(string invoiceText, CancellationToken cancellationToken = default)
    {
        Extraction first = await fast.ExtractAsync(invoiceText, cancellationToken);
        return AcceptFast(first) ?? Escalate(first, await strong.ExtractAsync(invoiceText, cancellationToken));
    }

    // Many invoices: every fast reading first, then the strong model on the rest. One model swap in total.
    public async Task<IReadOnlyList<CascadeResult>> ExtractManyAsync(
        IReadOnlyList<string> invoiceTexts, CancellationToken cancellationToken = default)
    {
        var firsts = new Extraction[invoiceTexts.Count];
        var results = new CascadeResult?[invoiceTexts.Count];

        for (int i = 0; i < invoiceTexts.Count; i++)
        {
            firsts[i] = await fast.ExtractAsync(invoiceTexts[i], cancellationToken);
            results[i] = AcceptFast(firsts[i]);
        }

        for (int i = 0; i < invoiceTexts.Count; i++)
            results[i] ??= Escalate(firsts[i], await strong.ExtractAsync(invoiceTexts[i], cancellationToken));

        return results.Select(r => r!).ToList();
    }

    // Many invoices: every fast reading first, then the strong model on the rest. One model swap in total.
    public async Task<IReadOnlyList<CascadeResult>> ExtractManyAsync(
        IReadOnlyList<string> invoiceTexts, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var firsts = new Extraction[invoiceTexts.Count];
        var results = new CascadeResult?[invoiceTexts.Count];

        for (int i = 0; i < invoiceTexts.Count; i++)
        {
            firsts[i] = await fast.ExtractAsync(invoiceTexts[i], cancellationToken);
            results[i] = AcceptFast(firsts[i]);
            progress?.Report($"  fast   {i + 1}/{invoiceTexts.Count}: {(results[i] is null ? "escalate" : "accepted")}");
        }

        for (int i = 0; i < invoiceTexts.Count; i++)
        {
            if (results[i] is not null) continue;
            results[i] = Escalate(firsts[i], await strong.ExtractAsync(invoiceTexts[i], cancellationToken));
            progress?.Report($"  strong {i + 1}/{invoiceTexts.Count}: {results[i]!.Why}");
        }

        return results.Select(r => r!).ToList();
    }

    // A misread almost never adds up, so "passed every rule" is a cheap, deterministic signal to stop here
    private CascadeResult? AcceptFast(Extraction first) =>
        first is Invoice invoice && InvoiceMatching.Match(invoice, data) is { Result: Valid } accepted
            ? new CascadeResult(accepted.Invoice, accepted.Result, "fast", "Passed every rule.")
            : null;

    private CascadeResult Escalate(Extraction first, Extraction second) => second switch
    {
        Invoice invoice => Decide(first, invoice),
        ExtractionFailed failed => new CascadeResult(failed, new Rejected(failed.Reason), "strong",
                                                     "The strong model couldn't read it either."),
        null => throw new UnreachableException("ExtractAsync never returns an empty Extraction."),
    };

    private CascadeResult Decide(Extraction first, Invoice strongInvoice)
    {
        MatchResult match = InvoiceMatching.Match(strongInvoice, data);

        if (match.Result is Valid)
            return new CascadeResult(match.Invoice, match.Result, "strong", "The fast reading failed the rules; the strong reading passed.");

        // Two independent readings failing for the SAME reasons: the problem is in the invoice, not in the reading
        bool sameProblems = first is Invoice firstInvoice
            && InvoiceMatching.Match(firstInvoice, data).Result is NeedsReview fastReview
            && match.Result is NeedsReview strongReview
            && fastReview.Reasons.SequenceEqual(strongReview.Reasons);

        string why = sameProblems
            ? "Both readings fail for the same reasons: the invoice itself is probably wrong."
            : "The strong reading fails too, and the readings disagree: a person checks.";

        return new CascadeResult(match.Invoice, match.Result, "strong", why);
    }
}