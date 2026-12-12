using System.Text.Json;
using InvoiceDesk.Core;

namespace InvoiceDesk.Samples;

// The demo world: 20 golden invoices, our supplier list and purchase orders (two "wrong" on purpose)
public sealed class DemoData
{
    public required IReadOnlyList<GoldenCase> Cases { get; init; }
    public required MasterData Data { get; init; }
    public required IReadOnlyList<MatchResult> Processed { get; init; }   // the TRUE invoices, matched in C#

    public static DemoData Load(string samplesFolder)
    {
        List<GoldenCase> cases = Directory.GetFiles(samplesFolder, "*.expected.json").Order()
            .Select(path => JsonSerializer.Deserialize<GoldenCase>(File.ReadAllText(path))!)
            .ToList();

        var data = new MasterData(
            suppliers:
            [
                new("DE123456789", "Delta Freight GmbH", "DE"),
                new("NL123456789B01", "Lumen Office BV", "NL"),
                new("SE556677889901", "Nordic Paper AB", "SE"),
                new("1234567890", "Anka Temizlik Ltd. Şti.", "TR"),
                new("9876543217", "Başkent Kırtasiye A.Ş.", "TR"),
                new("1111111114", "Ege Güvenlik Hizmetleri A.Ş.", "TR"),
            ],
            orders: cases
                .Where(c => c.Invoice.PurchaseOrder is not null)
                .Select(c => new PurchaseOrder(c.Invoice.PurchaseOrder!, c.Invoice.SupplierVatId, c.Invoice.Net,
                                               c.Invoice.Currency, FullyInvoiced: false))
                .Select(o => o.Number switch
                {
                    "PO-76" => o with { FullyInvoiced = true },                          // already used up
                    "PO-79" => o with { NetAmount = Math.Round(o.NetAmount * 0.8m, 2) },  // 20 % smaller than the invoice
                    _ => o,
                }));

        return new DemoData
        {
            Cases = cases,
            Data = data,
            Processed = cases.Select(c => InvoiceMatching.Match(c.Invoice, data)).ToList(),
        };
    }
}