using Microsoft.EntityFrameworkCore;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Insights;

// What the dashboards call collected: money received from residents, and dues paid out of a deposit that is already held.
// The finance pages show new money only, because a deposit was received earlier.
public sealed class Collected
{
    public DateOnly On { get; init; }
    public string Method { get; init; } = "";
    public decimal Amount { get; init; }
    public int? PropertyId { get; init; }

    public static IQueryable<Collected> From(NestStayDbContext db) => db.Receipts.AsNoTracking().Select(r => new Collected { On = r.ReceivedOn, Method = r.Method, Amount = r.Amount, PropertyId = r.PropertyId })
        .Concat(db.Payments.AsNoTracking().Where(p => p.ReceiptId == null).Select(p => new Collected { On = p.PaidOn, Method = p.Method, Amount = p.Amount, PropertyId = p.Invoice!.PropertyId }));
}
