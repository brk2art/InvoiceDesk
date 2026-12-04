namespace InvoiceDesk.Core;

public sealed record InvoiceLine(string Description, decimal Quantity, decimal UnitPrice, decimal Amount);

public sealed record Invoice(
    string Number,
    string SupplierName,
    string SupplierCountry,     // two letters: "SE", "TR"
    string SupplierVatId,       // an EU VAT number, or a Turkish VKN (10 digits)
    DateOnly IssueDate,
    DateOnly DueDate,
    string? PurchaseOrder,
    string Currency,
    decimal Net,
    decimal VatRate,            // 0.20 means 20 %
    decimal Vat,
    decimal Withholding,        // tevkifat: KDV the buyer pays to the tax office; 0 outside Turkey
    decimal Total,              // the amount payable: Net + Vat - Withholding
    IReadOnlyList<InvoiceLine> Lines);
