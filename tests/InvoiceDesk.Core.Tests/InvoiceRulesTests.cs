using InvoiceDesk.Core;

public class InvoiceRulesTests
{
    // An EU invoice: everything adds up. Each test changes one thing with "with".
    private static Invoice ValidInvoice() => new(
        Number: "INV-2041",
        SupplierName: "Nordic Paper AB",
        SupplierCountry: "SE",
        SupplierVatId: "SE556677889901",
        IssueDate: new DateOnly(2026, 11, 28),
        DueDate: new DateOnly(2026, 12, 28),
        PurchaseOrder: "PO-77",
        Currency: "EUR",
        Net: 98.00m, VatRate: 0.25m, Vat: 24.50m, Withholding: 0m, Total: 122.50m,
        Lines:
        [
            new("Copy paper A4, 500 sheets", 2, 4.50m, 9.00m),
            new("Toner cartridge", 1, 89.00m, 89.00m),
        ]);

    // A Turkish cleaning service invoice: 20 % KDV, half of it withheld (tevkifat 5/10)
    private static Invoice TurkishInvoice() => new(
        Number: "ABC2026000000123",
        SupplierName: "Anka Temizlik Ltd. Şti.",
        SupplierCountry: "TR",
        SupplierVatId: "1234567890",
        IssueDate: new DateOnly(2026, 11, 30),
        DueDate: new DateOnly(2026, 12, 30),
        PurchaseOrder: null,
        Currency: "TRY",
        Net: 1000.00m, VatRate: 0.20m, Vat: 200.00m, Withholding: 100.00m, Total: 1100.00m,
        Lines: [new("Temizlik hizmeti, Kasım 2026", 1, 1000.00m, 1000.00m)]);

    // ---- EU invoices ----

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

    [Fact]
    public void Every_outcome_has_a_label()
    {
        // No "_ =>" arm: CheckResult is closed, so the compiler knows these three are all the outcomes.
        static string Label(CheckResult result) => result switch
        {
            Valid => "valid",
            NeedsReview review => $"needs review ({review.Reasons.Count} reasons)",
            Rejected rejected => $"rejected: {rejected.Reason}",
        };

        Assert.Equal("valid", Label(InvoiceRules.Check(ValidInvoice())));
        Assert.Equal("rejected: The invoice has no lines.", Label(InvoiceRules.Check(ValidInvoice() with { Lines = [] })));
    }

    // ---- Turkish invoices ----

    [Fact]
    public void A_turkish_invoice_with_tevkifat_is_valid()
    {
        Assert.IsType<Valid>(InvoiceRules.Check(TurkishInvoice()));
    }

    [Fact]
    public void A_misread_vkn_needs_review()
    {
        Invoice invoice = TurkishInvoice() with { SupplierVatId = "1234567891" };   // last digit wrong

        NeedsReview review = Assert.IsType<NeedsReview>(InvoiceRules.Check(invoice));
        Assert.Contains(review.Reasons, r => r.Contains("VKN"));
    }

    [Fact]
    public void The_old_18_percent_kdv_needs_review()
    {
        // Everything adds up at 18 %, but 18 % stopped being a Turkish rate in July 2023
        Invoice invoice = TurkishInvoice() with { VatRate = 0.18m, Vat = 180.00m, Withholding = 90.00m, Total = 1090.00m };

        NeedsReview review = Assert.IsType<NeedsReview>(InvoiceRules.Check(invoice));
        Assert.Contains(review.Reasons, r => r.Contains("KDV rate"));
    }

    [Fact]
    public void A_number_read_together_with_its_label_needs_review()
    {
        Invoice invoice = ValidInvoice() with { Number = "Invoice No: INV-2041" };

        NeedsReview review = Assert.IsType<NeedsReview>(InvoiceRules.Check(invoice));
        Assert.Contains(review.Reasons, r => r.Contains("label"));
    }

    [Theory]
    [InlineData("1234567890", true)]
    [InlineData("9876543217", true)]
    [InlineData("1111111114", true)]
    [InlineData("1234567891", false)]   // wrong check digit
    [InlineData("123456789", false)]    // 9 digits
    [InlineData("12345678AB", false)]   // letters
    public void Vkn_check_digit(string vkn, bool expected)
    {
        Assert.Equal(expected, TurkishTax.IsValidVkn(vkn));
    }
}