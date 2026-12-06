using InvoiceDesk.Core;
using Microsoft.Extensions.AI;

namespace InvoiceDesk.Ai;

public sealed record ExtractionFailed(string Reason);

// C# 15 union: an extraction is either an Invoice or a failure. Two unrelated types, one result.
public union Extraction(Invoice, ExtractionFailed);

public sealed class InvoiceExtractor(IChatClient client)
{
    // Fixed instructions first, the changing invoice last (prompt caching, step 1).
    // Change ONE thing per run, then measure. Run 3 changed three things at once and fell to 5/20.
    private const string Instructions = """
        Extract the invoice below. Copy names exactly as written, including ş, ğ, ı, ü, ç, ö and "A.Ş.".
        Dates: copy them exactly as printed, for example 13.11.2026. Don't convert them.
        Amounts: read them in the document's own format. In Turkish documents the dot groups thousands
        and the comma marks the decimals.
        SupplierVatId: the full VAT number including its country prefix (SE…, NL…, DE…), or the 10-digit VKN.
        VatRate is a fraction: 20 % = 0.20. Withholding is a positive amount, 0 when there is none.

        Turkish invoice labels:
        Fatura No = Number. VKN = SupplierVatId.
        Fatura Tarihi = IssueDateAsPrinted. Vade Tarihi = DueDateAsPrinted.
        Mal Hizmet Toplam Tutarı = Net (the amount before KDV). Hesaplanan KDV = Vat.
        KDV Tevkifatı = Withholding. Ödenecek Tutar = Total (the amount to pay).
        """;

    // A PDF with a text layer: PdfPig already read the text, the model only structures it
    public async Task<Extraction> ExtractAsync(string invoiceText, CancellationToken cancellationToken = default)
    {
        ChatResponse<ExtractedInvoice> response = await client.GetResponseAsync<ExtractedInvoice>(
            $"{Instructions}\n\n{invoiceText}",
            new ChatOptions { Temperature = 0 },
            cancellationToken: cancellationToken);

        return ToExtraction(response);
    }

    // A scan: no text layer, so the model reads the pixels. Same instructions, same schema, same conversion.
    public async Task<Extraction> ExtractFromImageAsync(
        byte[] image, string mediaType = "image/png", CancellationToken cancellationToken = default)
    {
        ChatMessage message = new(ChatRole.User, [new TextContent(Instructions), new DataContent(image, mediaType)]);

        ChatResponse<ExtractedInvoice> response = await client.GetResponseAsync<ExtractedInvoice>(
            [message],
            new ChatOptions { Temperature = 0 },
            cancellationToken: cancellationToken);

        return ToExtraction(response);
    }

    private static Extraction ToExtraction(ChatResponse<ExtractedInvoice> response)
    {
        if (response.TryGetResult(out ExtractedInvoice? extracted))
            return extracted.ToInvoice();   // C# converts: dates, the withholding sign, "absent"

        string start = response.Text.Length > 100 ? response.Text[..100] : response.Text;
        return new ExtractionFailed($"The answer didn't fit the schema: {start}");
    }
}