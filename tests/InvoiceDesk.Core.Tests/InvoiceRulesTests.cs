using InvoiceDesk.Core;

public class InvoiceRulesTests
{
    // The invoice from step 1, as data. Each test changes one thing with "with".
    private static Invoice ValidInvoice() => new(
        Number: "INV-2041",
        SupplierName: "Nordic Paper AB",
        SupplierVatId: "SE556677889901",
        IssueDate: new DateOnly(2026, 11, 28),
        DueDate: new DateOnly(2026, 12, 28),
        PurchaseOrder: "PO-77",
        Currency: "EUR",
        Net: 98.00m, VatRate: 0.25m, Vat: 24.50m, Total: 122.50m,
        Lines:
        [
            new("Copy paper A4, 500 sheets", 2, 4.50m, 9.00m),
            new("Toner cartridge", 1, 89.00m, 89.00m),
        ]);

    [Fact]
    public void A_correct_invoice_is_valid()
    {
        Assert.IsType<Valid>(InvoiceRules.Check(ValidInvoice()));
    }

    [Fact]
    public void A_wrong_total_needs_review_and_says_why()
    {
        Invoice invoice = ValidInvoice() with { Total = 130.00m };

        NeedsReview review = Assert.IsType<NeedsReview>(InvoiceRules.Check(invoice));
        Assert.Contains(review.Reasons, r => r.Contains("total"));
    }

    [Fact]
    public void An_invoice_without_lines_is_rejected()
    {
        Invoice invoice = ValidInvoice() with { Lines = [] };

        Assert.IsType<Rejected>(InvoiceRules.Check(invoice));
    }

    [Fact]
    public void Money_rounds_half_away_from_zero_not_to_even()
    {
        // 0.10 × 25 % = 0.025. On an invoice that's 0.03. .NET's default rounding gives 0.02.
        Assert.Equal(0.02m, Math.Round(0.025m, 2));
        Assert.Equal(0.03m, Math.Round(0.025m, 2, MidpointRounding.AwayFromZero));
    }
}