using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Saas;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Billing;

// Receipts and invoices are rendered once, stored, and served from storage afterwards, so a copy downloaded
// next year matches the one downloaded today. The owning row decides who may read them. An invoice that gained a line,
// such as a credit note, gets a new version; the earlier one is kept.
public sealed class BillingDocumentService(NestStayDbContext db, ITenantContext tenant, FileStore files, BrandingService branding)
{
    // residentId limits the lookup to a resident's own payment. Staff are limited by the query filters.
    public async Task<(byte[] Content, string Name)> Receipt(int paymentId, int? residentId, CancellationToken cancellationToken)
    {
        var payment = await db.Payments.AsNoTracking().Where(p => p.Id == paymentId && (residentId == null || p.Invoice!.ResidentId == residentId)).Select(p => new
        {
            p.Id, p.Amount, p.Method, p.PaidOn, p.Reference, p.InvoiceId, p.Invoice!.Month, Resident = p.Invoice.Resident!.Name, Property = p.Invoice.Resident.Room!.Property!.Name, Room = p.Invoice.Resident.Room.Number,
            p.ReceiptId, Whole = p.Receipt == null || p.Receipt.Amount == p.Amount && p.Receipt.Status == "Completed"
        }).SingleOrDefaultAsync(cancellationToken) ?? throw ApiException.NotFound("Receipt not found.");
        // Part of a larger payment, or one that was reversed: the receipt for the money itself says so.
        if (!payment.Whole) return await Money(payment.ReceiptId!.Value, residentId, cancellationToken);
        var brand = await branding.ForDocuments(cancellationToken);
        return await Stored("receipt", payment.Id, $"NestStay-receipt-{payment.Id}", () => Pdf.Document("Payment receipt", $"Receipt #{payment.Id}",
        [
            ("Resident", payment.Resident), ("Property", payment.Property), ("Room", payment.Room), ("Invoice", $"#{payment.InvoiceId} for {payment.Month}"), ("Amount received", Pdf.Amount(payment.Amount)),
            ("Method", payment.Method), ("Paid on", payment.PaidOn.ToString("dd MMM yyyy")), ("Reference", payment.Reference.StartsWith("__neststay_idem:") || payment.Reference == "" ? "-" : payment.Reference)
        ], Recorded(brand), brand), cancellationToken);
    }

    // The receipt for one sum of money, however many invoices it settled.
    public async Task<(byte[] Content, string Name)> Money(int receiptId, int? residentId, CancellationToken cancellationToken)
    {
        var receipt = await db.Receipts.AsNoTracking().Where(r => r.Id == receiptId && (residentId == null || r.ResidentId == residentId)).Select(r => new
        {
            r.Id, r.Amount, r.Method, r.ReceivedOn, r.Reference, r.Status, r.Note, r.ReversesId, r.GatewayPaymentId, Resident = r.Resident!.Name, Property = r.Resident.Room!.Property!.Name, Room = r.Resident.Room.Number
        }).SingleOrDefaultAsync(cancellationToken) ?? throw ApiException.NotFound("Receipt not found.");
        var parts = await db.Payments.AsNoTracking().Where(p => p.ReceiptId == receiptId).GroupBy(p => new { p.InvoiceId, p.Invoice!.Month, p.Invoice.Kind }).Select(g => new { g.Key.InvoiceId, g.Key.Month, g.Key.Kind, Amount = g.Sum(p => p.Amount) }).OrderBy(g => g.InvoiceId).ToListAsync(cancellationToken);
        List<(string, string)> rows = [("Resident", receipt.Resident), ("Property", receipt.Property), ("Room", receipt.Room), (receipt.Amount < 0 ? "Amount reversed" : "Amount received", Pdf.Amount(Math.Abs(receipt.Amount))), ("Method", receipt.Method), (receipt.Amount < 0 ? "Reversed on" : "Received on", receipt.ReceivedOn.ToString("dd MMM yyyy")),
            ("Reference", receipt.GatewayPaymentId ?? (receipt.Reference.StartsWith(ReceiptService.LegacyKeyPrefix) || receipt.Reference == "" ? "-" : receipt.Reference))];
        rows.AddRange(parts.Where(p => p.Amount != 0).Select(p => ($"{p.Kind} invoice #{p.InvoiceId}", $"{Pdf.Amount(Math.Abs(p.Amount))} for {p.Month}")));
        if (receipt.Amount - parts.Sum(p => p.Amount) is var kept && kept > 0) rows.Add(("Kept as advance", Pdf.Amount(kept)));
        var brand = await branding.ForDocuments(cancellationToken);
        if (receipt.Status != "Completed")
        {
            var original = receipt.ReversesId ?? receipt.Id;
            if (receipt.Status == "Reversal") rows.Add(("Reason", receipt.Note));
            return (Pdf.Document(receipt.Status == "Reversal" ? "Payment reversal" : "Reversed payment", $"Receipt #P{original}", rows, receipt.Status == "Reversal" ? "This entry cancels the payment above." : "This payment was reversed and is no longer valid as a receipt.", brand), $"NestStay-payment-{receipt.Id}-reversed.pdf");
        }
        return await Stored("money", receipt.Id, $"NestStay-payment-{receipt.Id}", () => Pdf.Document("Payment receipt", $"Receipt #P{receipt.Id}", rows, Recorded(brand), brand), cancellationToken);
    }

    public async Task<(byte[] Content, string Name)> Invoice(int invoiceId, int? residentId, CancellationToken cancellationToken)
    {
        var invoice = await db.Invoices.AsNoTracking().Where(i => i.Id == invoiceId && (residentId == null || i.ResidentId == residentId)).Select(i => new
        {
            i.Id, i.ResidentId, i.Month, i.Kind, i.PeriodStart, i.PeriodEnd, i.DueDate, i.Amount, i.CreatedAt, i.CancelledAt, Resident = i.Resident!.Name, Property = i.Resident.Room!.Property!.Name, Room = i.Resident.Room.Number
        }).SingleOrDefaultAsync(cancellationToken) ?? throw ApiException.NotFound("Invoice not found.");
        var lines = await db.InvoiceLines.AsNoTracking().Where(l => l.InvoiceId == invoiceId).OrderBy(l => l.Id).ToListAsync(cancellationToken);
        // What was unpaid when this invoice was raised, so the figure does not depend on when it is downloaded.
        var earlier = (await db.InvoiceLines.Where(l => l.Invoice!.ResidentId == invoice.ResidentId && l.InvoiceId != invoiceId && l.CreatedAt < invoice.CreatedAt).SumAsync(l => (decimal?)l.Amount, cancellationToken) ?? 0m)
            - (await db.Payments.Where(p => p.Invoice!.ResidentId == invoice.ResidentId && p.InvoiceId != invoiceId && p.CreatedAt < invoice.CreatedAt).SumAsync(p => (decimal?)p.Amount, cancellationToken) ?? 0m);
        var changed = lines.Select(l => l.CreatedAt).Append(invoice.CancelledAt ?? invoice.CreatedAt).Max();
        var title = invoice.CancelledAt == null ? $"{invoice.Kind} invoice" : "Cancelled invoice";
        List<(string, string)> facts = [("Resident", invoice.Resident), ("Property", invoice.Property), ("Room", invoice.Room), ("Billing month", invoice.Month), ("Due date", invoice.DueDate.ToString("dd MMM yyyy")), ("Issued", invoice.CreatedAt.ToOffset(TimeSpan.FromMinutes(330)).ToString("dd MMM yyyy"))];
        if (invoice.PeriodStart is { } first && invoice.PeriodEnd is { } last) facts.Add(("Period", $"{first:dd MMM yyyy} to {last:dd MMM yyyy}"));
        if (earlier > 0) facts.Add(("Earlier dues", Pdf.Amount(earlier)));
        var brand = await branding.ForDocuments(cancellationToken);
        const string Note = "Payments received are shown on separate receipts.";
        return await Stored("invoice", invoice.Id, $"NestStay-invoice-{invoice.Id}", () => lines.Count <= 1 && invoice.CancelledAt == null
            ? Pdf.Document(title, $"Invoice #{invoice.Id}", [.. facts.Take(4), ("Amount", Pdf.Amount(invoice.Amount)), .. facts.Skip(4)], Note, brand)
            : Pdf.Table(title, $"Invoice #{invoice.Id}", facts, [("Date", false), ("Details", false), ("Type", false), ("Amount", true)], lines.Select(l => new[] { l.OccurredOn.ToString("dd MMM yyyy"), l.Description, l.Kind, Pdf.Number(l.Amount) }).ToList(), [["", "Total", "", Pdf.Amount(invoice.Amount)]], Note, brand), cancellationToken, changed);
    }

    static string Recorded(Brand brand) => brand.Own ? "Recorded by the property." : "Recorded by the property in NestStay.";

    public async Task<(byte[], string)> Stored(string type, int ownerId, string name, Func<byte[]> render, CancellationToken cancellationToken, DateTimeOffset? changedAt = null)
    {
        var copies = db.Attachments.AsNoTracking().Where(a => a.OwnerType == type && a.OwnerId == ownerId);
        var existing = await (changedAt is { } since ? copies.Where(a => a.CreatedAt >= since).OrderByDescending(a => a.Id) : copies.OrderBy(a => a.Id)).FirstOrDefaultAsync(cancellationToken);
        if (existing != null) return (await files.Read(existing.StorageKey, existing.Content, cancellationToken), existing.FileName);
        var bytes = render();
        var (key, inline) = await files.Save(tenant.TenantId, type + "s", bytes, "application/pdf", cancellationToken);
        var file = new Attachment { OwnerType = type, OwnerId = ownerId, FileName = name + ".pdf", ContentType = "application/pdf", SizeBytes = bytes.Length, StorageKey = key, Content = inline, UploadedByUserId = tenant.UserId };
        db.Attachments.Add(file);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch { await files.Discard(key); throw; }
        return (bytes, file.FileName);
    }
}
