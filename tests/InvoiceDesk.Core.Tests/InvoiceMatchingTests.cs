using InvoiceDesk.Core;

public class InvoiceMatchingTests
{
    private static readonly MasterData Data = new(
        suppliers:
        [
            new("SE556677889901", "Nordic Paper AB", "SE"),
            new("1234567890", "Anka Temizlik Ltd. Şti.", "TR"),
        ],
        orders:
        [
            new("PO-77", "SE556677889901", 98.00m, "EUR", FullyInvoiced: false),
            new("PO-78", "SE556677889901", 50.00m, "EUR", FullyInvoiced: false),
            new("PO-79", "SE556677889901", 98.00m, "EUR", FullyInvoiced: true),
            new("PO-80", "1234567890", 98.00m, "EUR", FullyInvoiced: false),
        ]);

    // The step 2 invoice, but with the supplier name misread, as llama3.2 does
    private static Invoice EuInvoice() => new(
        Number: "INV-2041",
        SupplierName: "Nordic Papr A.B.",
        SupplierCountry: "XX",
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

    [Fact]
    public void A_matching_invoice_is_valid_and_gets_the_official_name_and_country()
    {
        MatchResult match = InvoiceMatching.Match(EuInvoice(), Data);

        Assert.IsType<Valid>(match.Result);
        Assert.Equal("Nordic Paper AB", match.Invoice.SupplierName);   // from our data, not the PDF
        Assert.Equal("SE", match.Invoice.SupplierCountry);
    }

    [Fact]
    public void The_vat_id_is_found_however_it_was_typed()
    {
        MatchResult match = InvoiceMatching.Match(EuInvoice() with { SupplierVatId = "se 5566-7788 9901" }, Data);

        Assert.IsType<Valid>(match.Result);
    }

    [Fact]
    public void A_vat_id_without_its_country_prefix_is_not_guessed()
    {
        // llama3.2 dropped "SE" in step 2. Matching it anyway would be guessing.
        MatchResult match = InvoiceMatching.Match(EuInvoice() with { SupplierVatId = "556677889901" }, Data);

        NeedsReview review = Assert.IsType<NeedsReview>(match.Result);
        Assert.Contains(review.Reasons, r => r.Contains("supplier list"));
    }

    [Theory]
    [InlineData("PO-99", "doesn't exist")]
    [InlineData("PO-80", "another supplier")]
    [InlineData("PO-79", "already fully invoiced")]
    [InlineData("PO-78", "more than the order")]
    public void A_purchase_order_problem_needs_review(string order, string expectedReason)
    {
        MatchResult match = InvoiceMatching.Match(EuInvoice() with { PurchaseOrder = order }, Data);

        NeedsReview review = Assert.IsType<NeedsReview>(match.Result);
        Assert.Contains(review.Reasons, r => r.Contains(expectedReason));
    }
}