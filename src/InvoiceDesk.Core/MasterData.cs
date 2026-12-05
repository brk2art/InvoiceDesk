namespace InvoiceDesk.Core;

public sealed record Supplier(string VatId, string Name, string Country);

public sealed record PurchaseOrder(string Number, string SupplierVatId, decimal NetAmount, string Currency, bool FullyInvoiced);

// Our own data: the truth about suppliers and orders, whatever a PDF says
public sealed class MasterData(IEnumerable<Supplier> suppliers, IEnumerable<PurchaseOrder> orders)
{
    private readonly Dictionary<string, Supplier> _suppliers = suppliers.ToDictionary(s => Normalize(s.VatId));

    // Bad data fails loudly HERE. A model repeats whatever a tool gives it ("-43.30", without blinking).
    private readonly Dictionary<string, PurchaseOrder> _orders = orders
        .Select(o => o.NetAmount > 0
            ? o
            : throw new ArgumentException($"Purchase order {o.Number} has a net amount of {o.NetAmount}; an order must be positive."))
        .ToDictionary(o => Normalize(o.Number));

    public Supplier? FindSupplier(string vatId) => _suppliers.GetValueOrDefault(Normalize(vatId));

    public PurchaseOrder? FindPurchaseOrder(string number) => _orders.GetValueOrDefault(Normalize(number));

    // "se 5566-7788 9901" and "SE556677889901" are the same ID typed differently.
    // But "556677889901" without its prefix is NOT matched: we don't guess the country.
    public static string Normalize(string id) =>
        new string(id.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
}