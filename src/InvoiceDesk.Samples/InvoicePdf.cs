using InvoiceDesk.Core;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System.Globalization;

namespace InvoiceDesk.Samples;

public static class InvoicePdf
{
    private sealed record Labels(string Title, string TaxId, string Number, string Issued, string Due, string Order,
        string Description, string Quantity, string UnitPrice, string Amount,
        string Net, string Vat, string Withholding, string Payable, string DateFormat, CultureInfo Culture);

    private static readonly Labels English = new("INVOICE", "VAT number", "Invoice no.", "Date", "Due date",
        "Purchase order", "Description", "Qty", "Unit price", "Amount",
        "Net", "VAT", "Withholding", "Total to pay", "yyyy-MM-dd", CultureInfo.GetCultureInfo("en-GB"));

    private static readonly Labels Turkish = new("FATURA", "VKN", "Fatura No", "Fatura Tarihi", "Vade Tarihi",
        "Sipariş No", "Mal / Hizmet", "Miktar", "Birim Fiyat", "Tutar",
        "Mal Hizmet Toplam Tutarı", "Hesaplanan KDV", "KDV Tevkifatı", "Ödenecek Tutar", "dd.MM.yyyy",
        CultureInfo.GetCultureInfo("tr-TR"));

    public static void Save(Invoice invoice, bool turkish, string pathWithoutExtension)
    {
        Labels l = turkish ? Turkish : English;

        // N2 with the culture: en-GB writes 1,240.00 – tr-TR writes 1.240,00
        string Money(decimal value) => $"{value.ToString("N2", l.Culture)} {invoice.Currency}";
        string Date(DateOnly date) => date.ToString(l.DateFormat, l.Culture);
        string Rate(decimal rate) => turkish ? $"%{rate * 100:0.##}" : $"{rate * 100:0.##}%";

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(x => x.FontSize(10));

                page.Header().Column(col =>
                {
                    col.Item().Text(l.Title).FontSize(22).Bold();
                    col.Item().PaddingTop(10).Text(invoice.SupplierName).FontSize(13).SemiBold();
                    col.Item().Text($"{l.TaxId}: {invoice.SupplierVatId}");
                    col.Item().PaddingTop(10).Text($"{l.Number}: {invoice.Number}");
                    col.Item().Text($"{l.Issued}: {Date(invoice.IssueDate)}     {l.Due}: {Date(invoice.DueDate)}");
                    if (invoice.PurchaseOrder is not null)
                        col.Item().Text($"{l.Order}: {invoice.PurchaseOrder}");
                });

                page.Content().PaddingVertical(20).Column(col =>
                {
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(5);
                            c.RelativeColumn(1);
                            c.RelativeColumn(2);
                            c.RelativeColumn(2);
                        });

                        table.Header(h =>
                        {
                            h.Cell().BorderBottom(1).Text(l.Description).Bold();
                            h.Cell().BorderBottom(1).AlignRight().Text(l.Quantity).Bold();
                            h.Cell().BorderBottom(1).AlignRight().Text(l.UnitPrice).Bold();
                            h.Cell().BorderBottom(1).AlignRight().Text(l.Amount).Bold();
                        });

                        foreach (InvoiceLine line in invoice.Lines)
                        {
                            table.Cell().PaddingVertical(3).Text(line.Description);
                            table.Cell().PaddingVertical(3).AlignRight().Text(line.Quantity.ToString("0.##", l.Culture));
                            table.Cell().PaddingVertical(3).AlignRight().Text(Money(line.UnitPrice));
                            table.Cell().PaddingVertical(3).AlignRight().Text(Money(line.Amount));
                        }
                    });

                    col.Item().PaddingTop(15).AlignRight().Column(totals =>
                    {
                        totals.Item().Text($"{l.Net}: {Money(invoice.Net)}");
                        totals.Item().Text($"{l.Vat} ({Rate(invoice.VatRate)}): {Money(invoice.Vat)}");
                        if (invoice.Withholding != 0)
                            totals.Item().Text($"{l.Withholding}: -{Money(invoice.Withholding)}");
                        totals.Item().PaddingTop(5).Text($"{l.Payable}: {Money(invoice.Total)}").FontSize(12).Bold();
                    });
                });
            });
        });

        document.GeneratePdf($"{pathWithoutExtension}.pdf");

        // The same page as an image, with no text layer: what a scanner produces (a perfect one).
        // 110 dpi: a vision model turns pixels into tokens, and the default 288 dpi wouldn't fit Ollama's 4096-token context.
        document.GenerateImages(_ => $"{pathWithoutExtension}.png", new ImageGenerationSettings { RasterDpi = 110 });
    }
}