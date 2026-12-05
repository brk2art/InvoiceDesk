namespace InvoiceDesk.Core;

public sealed record MatchResult(Invoice Invoice, CheckResult Result);

public static class InvoiceMatching
{
    // C# knows exactly which lookups to make, so C# makes them: no model, no tools.
    public static MatchResult Match(Invoice invoice, MasterData data)
    {
        Supplier? supplier = data.FindSupplier(invoice.SupplierVatId);
        if (supplier is null)
            return new MatchResult(invoice, new NeedsReview([$"Supplier {invoice.SupplierVatId} isn't in our supplier list."]));

        // Name and country come from OUR data, not from what the model read on the PDF
        Invoice trusted = invoice with { SupplierName = supplier.Name, SupplierCountry = supplier.Country };

        CheckResult check = InvoiceRules.Check(trusted);
        if (check is Rejected) return new MatchResult(trusted, check);

        List<string> reasons = check is NeedsReview review ? [.. review.Reasons] : [];

        if (trusted.PurchaseOrder is { } number)
        {
            PurchaseOrder? order = data.FindPurchaseOrder(number);
            if (order is null)
            {
                reasons.Add($"Purchase order {number} doesn't exist.");
            }
            else
            {
                if (MasterData.Normalize(order.SupplierVatId) != MasterData.Normalize(trusted.SupplierVatId))
                    reasons.Add($"Purchase order {number} belongs to another supplier.");
                if (order.FullyInvoiced)
                    reasons.Add($"Purchase order {number} is already fully invoiced.");
                if (trusted.Net > order.NetAmount + 0.01m)
                    reasons.Add($"Net {trusted.Net} is more than the order's {order.NetAmount}.");
            }
        }

        return new MatchResult(trusted, reasons.Count == 0 ? new Valid() : new NeedsReview(reasons));
    }
}