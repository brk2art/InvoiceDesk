using System.Globalization;
using InvoiceDesk.Core;

namespace InvoiceDesk.Ai;

// What the model fills: dates exactly as printed. C# converts them, the model only copies.
public sealed record ExtractedInvoice(
    string Number,
    string SupplierName,
    string SupplierCountry,
    string SupplierVatId,
    string IssueDateAsPrinted,
    string DueDateAsPrinted,
    string? PurchaseOrder,
    string Currency,
    decimal Net,
    decimal VatRate,
    decimal Vat,
    decimal Withholding,
    decimal Total,
    IReadOnlyList<InvoiceLine> Lines)
{
    // Only formats that can't be confused for my suppliers: never MM/dd next to dd/MM
    private static readonly string[] DateFormats = ["dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd"];

    public Extraction ToInvoice()
    {
        if (!TryParseDate(IssueDateAsPrinted, out DateOnly issued))
            return new ExtractionFailed($"Issue date '{IssueDateAsPrinted}' isn't in a format I accept.");
        if (!TryParseDate(DueDateAsPrinted, out DateOnly due))
            return new ExtractionFailed($"Due date '{DueDateAsPrinted}' isn't in a format I accept.");

        // The PDF prints withholding as a deduction (-2.520,00); in the domain it's a positive amount.
        // "No purchase order" arrives as null, "", "-" or "N/A"; in the domain it's null.
        return new Invoice(Number, SupplierName, SupplierCountry, SupplierVatId, issued, due, Absent(PurchaseOrder),
            Currency, Net, VatRate, Vat, Math.Abs(Withholding), Total, Lines);
    }

    // C# decides what "absent" means, once, at the boundary
    private static string? Absent(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim() is "-" || value.Trim().ToUpperInvariant() is "N/A" or "NONE" or "NULL"
            ? null
            : value.Trim();

    private static bool TryParseDate(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}