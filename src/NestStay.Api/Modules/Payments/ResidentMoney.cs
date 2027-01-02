using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Residents;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Payments;

// A resident's own money page. Every query names the resident, and nothing here can change a figure.
public sealed class ResidentMoney(NestStayDbContext db, ReceiptService receipts, MeterService meters, OnlinePayments payments)
{
    public async Task<object> Get(int id, CancellationToken cancellationToken)
    {
        var resident = await db.Residents.AsNoTracking().Where(r => r.Id == id).Select(r => new { r.Status, r.Rent, r.RentPlan, r.Deposit, r.DepositAgreed }).SingleAsync(cancellationToken);
        var (due, advance) = (await receipts.Balances([id], cancellationToken)).GetValueOrDefault(id);
        var invoices = await db.Invoices.AsNoTracking().Where(i => i.ResidentId == id).OrderByDescending(i => i.DueDate).ThenByDescending(i => i.Id).Take(60).Select(i => new
        {
            i.Id, i.Kind, i.Month, i.PeriodStart, i.PeriodEnd, i.DueDate, i.Amount, Paid = i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m, Cancelled = i.CancelledAt != null, lines = i.Lines.OrderBy(l => l.Id).Select(l => new { l.Id, l.Kind, l.Description, l.Amount })
        }).AsSplitQuery().ToListAsync(cancellationToken);
        return new
        {
            due, overdue = (await receipts.Dues(id)).Where(d => d.DueDate < Clock.Today).Sum(d => d.Balance), advance, resident.Rent, resident.RentPlan,
            invoices = invoices.Select(i => new { i.Id, i.Kind, i.Month, i.PeriodStart, i.PeriodEnd, i.DueDate, i.Amount, i.Paid, balance = i.Amount - i.Paid, i.Cancelled, i.lines }),
            receipts = await db.Receipts.AsNoTracking().Where(r => r.ResidentId == id).OrderByDescending(r => r.ReceivedOn).ThenByDescending(r => r.Id).Take(60).Select(r => new { r.Id, r.Amount, r.Method, r.ReceivedOn, Reference = r.Reference.StartsWith(ReceiptService.LegacyKeyPrefix) ? "" : r.Reference, r.Status }).ToListAsync(cancellationToken),
            deposit = new { held = resident.Status == "Active" ? resident.Deposit : 0, agreed = resident.DepositAgreed, entries = await db.Ledger.AsNoTracking().Where(e => e.ResidentId == id).OrderByDescending(e => e.Id).Take(50).Select(e => new { e.Id, e.Kind, e.Amount, e.OccurredOn, e.Method, e.Note }).ToListAsync(cancellationToken) },
            refunds = await Refunds(id, cancellationToken), electricity = await meters.History(id), settlement = await Settlement(id, cancellationToken),
            online = await payments.Available(), attempts = await payments.Mine(id)
        };
    }

    public async Task<object> Refunds(int id, CancellationToken cancellationToken) => await db.Refunds.AsNoTracking().Where(r => r.ResidentId == id && r.Status != "Cancelled").OrderByDescending(r => r.Id).Take(20).Select(r => new { r.Id, r.Source, r.Amount, r.Status, r.Method, r.Reference, r.PaidOn, r.CreatedAt }).ToListAsync(cancellationToken);
    public async Task<object?> Settlement(int id, CancellationToken cancellationToken) => await db.Settlements.AsNoTracking().Where(s => s.ResidentId == id && (s.Status == "Approved" || s.Status == "Completed")).Select(s => new { s.Id, s.Status, s.CheckoutOn, s.Charges, s.Credits, s.DepositHeld, s.Payable, s.Refundable }).SingleOrDefaultAsync(cancellationToken);
}

[ApiController, Route("api/resident/money"), Authorize(Roles = Access.Resident)]
public sealed class ResidentMoneyController(ResidentMoney money, PortalService portal, ResidentLedger ledger, BillingDocumentService documents, SettlementService settlements) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Get(CancellationToken cancellationToken) => Ok(await money.Get((await portal.Current()).Id, cancellationToken));
    [HttpGet("statement")] public async Task<IActionResult> Statement(CancellationToken cancellationToken, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, [FromQuery] string format = "pdf") =>
        Tabular.File(Response, await ledger.Statement((await portal.Current()).Id, from, to, cancellationToken), format, "NestStay-statement");

    [HttpGet("receipts/{id:int}")]
    public async Task<IActionResult> Receipt(int id, CancellationToken cancellationToken)
    {
        var (content, name) = await documents.Money(id, (await portal.Current()).Id, cancellationToken);
        return FileRules.Private(Response, content, "application/pdf", name);
    }

    [HttpGet("settlement/{id:int}")]
    public async Task<IActionResult> Settlement(int id, CancellationToken cancellationToken)
    {
        var (content, name) = await settlements.Statement(id, (await portal.Current()).Id, cancellationToken);
        return FileRules.Private(Response, content, "application/pdf", name);
    }
}
