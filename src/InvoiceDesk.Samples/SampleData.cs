using InvoiceDesk.Core;

namespace InvoiceDesk.Samples;

// One golden case: the invoice as printed on the PDF, plus what the right answer is.
public sealed record GoldenCase(string Id, string Language, string? Mistake, string ExpectedVerdict, Invoice Invoice);

public static class SampleData
{
    private sealed record Supplier(string Name, string Country, string VatId, string Currency,
        decimal VatRate, decimal WithholdingRatio, (string Description, decimal UnitPrice)[] Products);

    private static readonly Supplier[] EuSuppliers =
    [
        new("Nordic Paper AB", "SE", "SE556677889901", "EUR", 0.25m, 0m,
            [("Copy paper A4, 500 sheets", 4.50m), ("Toner cartridge", 89.00m), ("Envelopes C4, 250 pcs", 18.90m)]),
        new("Delta Freight GmbH", "DE", "DE123456789", "EUR", 0.19m, 0m,
            [("Pallet transport Berlin–Hamburg", 420.00m), ("Waiting time, per hour", 55.00m), ("Fuel surcharge", 37.50m)]),
        new("Lumen Office BV", "NL", "NL123456789B01", "EUR", 0.21m, 0m,
            [("Office chair, ergonomic", 249.00m), ("Desk lamp LED", 39.95m), ("Monitor arm", 74.50m)]),
    ];

    // The VKNs are made up but have valid check digits. Withholding ratios are examples, not tax advice.
    private static readonly Supplier[] TrSuppliers =
    [
        new("Anka Temizlik Ltd. Şti.", "TR", "1234567890", "TRY", 0.20m, 0.5m,
            [("Ofis temizlik hizmeti, aylık", 18500.00m), ("Cam temizliği", 2750.00m)]),
        new("Başkent Kırtasiye A.Ş.", "TR", "9876543217", "TRY", 0.20m, 0m,
            [("A4 fotokopi kağıdı, 500 yaprak", 189.90m), ("Toner kartuşu", 2450.00m), ("Dosya klasörü", 64.50m)]),
        new("Ege Güvenlik Hizmetleri A.Ş.", "TR", "1111111114", "TRY", 0.20m, 0.7m,
            [("Güvenlik hizmeti, aylık", 42000.00m), ("Kamera sistemi bakımı", 3600.00m)]),
    ];

    public static IReadOnlyList<GoldenCase> Create()
    {
        var random = new Random(42);   // fixed seed: the same 20 invoices on every run
        var cases = new List<GoldenCase>();

        for (int i = 1; i <= 20; i++)
        {
            bool turkish = i > 12;     // 1–12 EU, 13–20 Turkish
            Supplier supplier = turkish ? TrSuppliers[i % TrSuppliers.Length] : EuSuppliers[i % EuSuppliers.Length];
            Invoice invoice = Build(random, supplier, i, turkish);

            // Five invoices are wrong on purpose: one broken thing each
            (string? mistake, invoice) = i switch
            {
                4 => ("total-wrong", invoice with { Total = invoice.Total + 10m }),
                8 => ("line-wrong", invoice with { Lines = [invoice.Lines[0] with { Amount = invoice.Lines[0].Amount + 5m }, .. invoice.Lines.Skip(1)] }),
                11 => ("due-before-issue", invoice with { DueDate = invoice.IssueDate.AddDays(-5) }),
                15 => ("old-kdv-18", WithRate(invoice, 0.18m, supplier.WithholdingRatio)),
                18 => ("vkn-typo", invoice with { SupplierVatId = BreakCheckDigit(invoice.SupplierVatId) }),
                _ => ((string?)null, invoice),
            };

            // No "_ =>" arm: CheckResult is closed
            string verdict = InvoiceRules.Check(invoice) switch
            {
                Valid => "Valid",
                NeedsReview => "NeedsReview",
                Rejected => "Rejected",
            };

            cases.Add(new GoldenCase($"{i:00}-{supplier.Country}", turkish ? "tr" : "en", mistake, verdict, invoice));
        }

        return cases;
    }

    private static Invoice Build(Random random, Supplier supplier, int i, bool turkish)
    {
        var lines = new List<InvoiceLine>();
        int lineCount = random.Next(1, 4);   // 1 to 3 lines

        for (int n = 0; n < lineCount; n++)
        {
            var (description, unitPrice) = supplier.Products[random.Next(supplier.Products.Length)];
            decimal quantity = random.Next(1, 11);
            lines.Add(new InvoiceLine(description, quantity, unitPrice, Money(quantity * unitPrice)));
        }

        DateOnly issued = new DateOnly(2026, 11, 1).AddDays(random.Next(0, 28));

        Invoice invoice = new(
            Number: turkish ? $"ABC2026{i:000000000}" : $"INV-{2040 + i}",
            SupplierName: supplier.Name,
            SupplierCountry: supplier.Country,
            SupplierVatId: supplier.VatId,
            IssueDate: issued,
            DueDate: issued.AddDays(30),
            PurchaseOrder: turkish ? null : $"PO-{70 + i}",
            Currency: supplier.Currency,
            Net: lines.Sum(l => l.Amount), VatRate: 0, Vat: 0, Withholding: 0, Total: 0,
            Lines: lines);

        return WithRate(invoice, supplier.VatRate, supplier.WithholdingRatio);
    }

    // Recompute VAT, withholding and total for a rate, so everything else stays consistent
    private static Invoice WithRate(Invoice invoice, decimal rate, decimal withholdingRatio)
    {
        decimal vat = Money(invoice.Net * rate);
        decimal withholding = Money(vat * withholdingRatio);
        return invoice with { VatRate = rate, Vat = vat, Withholding = withholding, Total = invoice.Net + vat - withholding };
    }

    // Change the last digit, so the VKN check digit no longer matches
    private static string BreakCheckDigit(string vkn) => vkn[..9] + (char)('0' + (vkn[9] - '0' + 1) % 10);

    private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}