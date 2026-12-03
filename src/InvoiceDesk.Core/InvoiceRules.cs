namespace InvoiceDesk.Core;

public static class InvoiceRules
{
    private const decimal Tolerance = 0.01m;   // one cent

    public static CheckResult Check(Invoice invoice)
    {
        // Not a usable invoice at all
        if (string.IsNullOrWhiteSpace(invoice.Number)) return new Rejected("The invoice has no number.");
        if (invoice.Lines.Count == 0) return new Rejected("The invoice has no lines.");
        if (invoice.Total <= 0) return new Rejected("The total is zero or negative.");

        // An invoice, but does it add up? Collect every problem, not just the first.
        var reasons = new List<string>();

        for (int i = 0; i < invoice.Lines.Count; i++)
        {
            InvoiceLine line = invoice.Lines[i];
            if (!Close(line.Quantity * line.UnitPrice, line.Amount))
                reasons.Add($"Line {i + 1}: {line.Quantity} × {line.UnitPrice} is not {line.Amount}.");
        }

        decimal linesTotal = invoice.Lines.Sum(l => l.Amount);
        if (!Close(linesTotal, invoice.Net))
            reasons.Add($"The lines add up to {linesTotal}, but net is {invoice.Net}.");

        decimal expectedVat = Math.Round(invoice.Net * invoice.VatRate, 2, MidpointRounding.AwayFromZero);
        if (!Close(expectedVat, invoice.Vat))
            reasons.Add($"VAT should be {expectedVat}, but is {invoice.Vat}.");

        if (!Close(invoice.Net + invoice.Vat, invoice.Total))
            reasons.Add($"Net + VAT is {invoice.Net + invoice.Vat}, but the total is {invoice.Total}.");

        if (invoice.DueDate < invoice.IssueDate)
            reasons.Add($"The due date {invoice.DueDate} is before the issue date {invoice.IssueDate}.");

        return reasons.Count == 0 ? new Valid() : new NeedsReview(reasons);
    }

    private static bool Close(decimal a, decimal b) => Math.Abs(a - b) <= Tolerance;
}