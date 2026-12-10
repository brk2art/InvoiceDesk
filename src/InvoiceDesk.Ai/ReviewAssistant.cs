using InvoiceDesk.Core;
using Microsoft.Extensions.AI;

namespace InvoiceDesk.Ai;

// Answers a reviewer's questions. The model chooses the lookups; C# does every lookup and every decision.
public sealed class ReviewAssistant
{
    private const string SystemPrompt = """
        You help a reviewer check supplier invoices. Use the tools to look things up; never guess data a tool
        can give you. When a tool says found = false, say what the problem is.
        Answer in two or three sentences, with the numbers and the reasons from the tools.
        """;

    private readonly IChatClient _client;
    private readonly Dictionary<string, MatchResult> _invoices;
    private readonly MasterData _data;
    private readonly List<AITool> _tools;

    public ReviewAssistant(IChatClient client, IEnumerable<MatchResult> processed, MasterData data)
    {
        _client = client;
        _data = data;
        _invoices = processed.ToDictionary(m => MasterData.Normalize(m.Invoice.Number));

        // Read-only tools: none of them changes anything
        _tools =
        [
            AIFunctionFactory.Create(FindInvoice, "find_invoice",
                "Finds a processed invoice by its number: amounts, purchase order number, verdict and the reasons it needs review."),
            AIFunctionFactory.Create(InvoicesNeedingReview, "invoices_needing_review",
                "Lists the invoices that need review. Optionally only those whose supplier name contains the given text."),
            AIFunctionFactory.Create(FindPurchaseOrder, "find_purchase_order",
                "Finds a purchase order by its number, for example PO-71: supplier, net amount, whether it is fully invoiced."),
            AIFunctionFactory.Create(FindSupplier, "find_supplier",
                "Finds a supplier in our supplier list by VAT number or Turkish VKN."),
        ];
    }

    // Step 7C: the agent reuses the same instructions and tools
    public static string Instructions => SystemPrompt;
    public IReadOnlyList<AITool> Tools => _tools;

    // The client must have UseFunctionInvocation in its pipeline: the caller decides how the loop runs
    public Task<ChatResponse> AskAsync(string question, CancellationToken cancellationToken = default) =>
        _client.GetResponseAsync(
            [new(ChatRole.System, SystemPrompt), new(ChatRole.User, question)],
            new ChatOptions { Tools = _tools, Temperature = 0 },
            cancellationToken);

    private object FindInvoice(string number)
    {
        if (!_invoices.TryGetValue(MasterData.Normalize(number), out MatchResult? match))
            return new { found = false, problem = $"No processed invoice with number {number}." };

        Invoice i = match.Invoice;
        bool verified = _data.FindSupplier(i.SupplierVatId) is not null;

        return new
        {
            found = true,
            number = i.Number,
            // Only a supplier found in OUR list is a fact; otherwise it's just what the PDF claims
            supplier = verified ? i.SupplierName : $"{i.SupplierName} (as printed on the invoice; NOT in our supplier list)",
            vatId = i.SupplierVatId,
            issued = i.IssueDate,
            due = i.DueDate,
            purchaseOrder = i.PurchaseOrder,
            currency = i.Currency,
            net = i.Net,
            vat = i.Vat,
            withholding = i.Withholding,
            total = i.Total,
            verdict = Verdict(match.Result),
            reasons = Reasons(match.Result),
        };
    }

    private object InvoicesNeedingReview(string? supplierNameContains = null) =>
        _invoices.Values
            .Where(m => m.Result is not Valid)
            .Where(m => supplierNameContains is null ||
                        m.Invoice.SupplierName.Contains(supplierNameContains, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.Invoice.Number)
            .Select(m => new {
                number = m.Invoice.Number,
                supplier = m.Invoice.SupplierName,
                verdict = Verdict(m.Result),
                reasons = Reasons(m.Result)
            })
            .ToList();

    private object FindPurchaseOrder(string number)
    {
        if (_data.FindPurchaseOrder(number) is { } order)
            return new { found = true, order };

        // The wrong KIND of argument gets an instruction back, not just "not found"
        if (_invoices.ContainsKey(MasterData.Normalize(number)))
            return new { found = false, problem = $"{number} is an invoice number, not a purchase order number. Call find_invoice first: it shows the invoice's purchase order." };

        return new { found = false, problem = $"Purchase order {number} doesn't exist." };
    }

    private object FindSupplier(string vatId)
    {
        string id = MasterData.Normalize(vatId);

        if (_invoices.ContainsKey(id))
            return new { found = false, problem = $"{vatId} is an invoice number, not a VAT number. Call find_invoice first: it shows the supplier's VAT number." };

        if (!id.Any(char.IsDigit))
            return new { found = false, problem = $"'{vatId}' is not a VAT number or VKN. Find the real number first." };

        if (id.Length == 10 && id.All(char.IsAsciiDigit) && !TurkishTax.IsValidVkn(id))
            return new { found = false, problem = $"{vatId} is not a valid VKN: the check digit doesn't match, so it is probably a typo." };

        if (_data.FindSupplier(id) is { } supplier)
            return new { found = true, supplier };

        return new { found = false, problem = $"{vatId} is not in our supplier list." };
    }

    private static string Verdict(CheckResult result) => result switch
    {
        Valid => "Valid",
        NeedsReview => "NeedsReview",
        Rejected => "Rejected",
    };

    private static IReadOnlyList<string> Reasons(CheckResult result) => result switch
    {
        Valid => [],
        NeedsReview review => review.Reasons,
        Rejected rejected => [rejected.Reason],
    };
}