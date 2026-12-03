namespace InvoiceDesk.Core;

public sealed record InvoiceLine(string Description, decimal Quantity, decimal UnitPrice, decimal Amount);

public sealed record Invoice(
    string Number,
    string SupplierName,
    string SupplierVatId,
    DateOnly IssueDate,
    DateOnly DueDate,
    string? PurchaseOrder,
    string Currency,
    decimal Net,
    decimal VatRate,          // 0.25 means 25 %
    decimal Vat,
    decimal Total,
    IReadOnlyList<InvoiceLine> Lines);
