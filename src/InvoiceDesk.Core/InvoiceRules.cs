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

        // A document number never contains spaces or a colon: "Invoice No: INV-2046" is the label, read along with it.
        // Without this rule, the cascade accepted that reading: a field no rule checks can be wrong and still pass.
        if (invoice.Number.Any(char.IsWhiteSpace) || invoice.Number.Contains(':'))
            reasons.Add($"Invoice number '{invoice.Number}' looks like it includes a label, not just the number.");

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

        // The amount payable: tevkifat (withholding) is the part of the VAT the buyer pays to the tax office
        decimal payable = invoice.Net + invoice.Vat - invoice.Withholding;
        if (!Close(payable, invoice.Total))
            reasons.Add($"Net + VAT − withholding is {payable}, but the total is {invoice.Total}.");

        if (invoice.Withholding < 0 || invoice.Withholding > invoice.Vat)
            reasons.Add($"Withholding {invoice.Withholding} must be between 0 and the VAT ({invoice.Vat}).");

        if (invoice.SupplierCountry == "TR")
        {
            if (!TurkishTax.IsValidVkn(invoice.SupplierVatId))
                reasons.Add($"{invoice.SupplierVatId} is not a valid VKN (the check digit doesn't match).");

            if (!TurkishTax.KdvRates.Contains(invoice.VatRate))
                reasons.Add($"KDV rate {invoice.VatRate * 100:0.##}% isn't a Turkish rate (0, 1, 10 or 20%).");
        }
        else if (invoice.Withholding != 0)
        {
            reasons.Add("Withholding (tevkifat) only applies to Turkish invoices.");
        }

        if (invoice.DueDate < invoice.IssueDate)
            reasons.Add($"The due date {invoice.DueDate} is before the issue date {invoice.IssueDate}.");

        return reasons.Count == 0 ? new Valid() : new NeedsReview(reasons);
    }

    private static bool Close(decimal a, decimal b) => Math.Abs(a - b) <= Tolerance;
}