using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed class SubscriptionInvoiceRow
{
    public int Id { get; init; }
    public int BusinessId { get; init; }
    public string Business { get; init; } = "";
    public string Number { get; init; } = "";
    public string Status { get; init; } = "";
    public string Purpose { get; init; } = "";
    public string PlanName { get; init; } = "";
    public string Cycle { get; init; } = "";
    public decimal Total { get; init; }
    public DateOnly DueOn { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? PaidAt { get; init; }
}

public sealed class SubscriptionPaymentRow
{
    public int Id { get; init; }
    public int BusinessId { get; init; }
    public string Business { get; init; } = "";
    public string Invoice { get; init; } = "";
    public decimal Amount { get; init; }
    public string Status { get; init; } = "";
    public string Method { get; init; } = "";
    public string Reference { get; init; } = "";
    public string Problem { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class PlatformTicketRow
{
    public int Id { get; init; }
    public int BusinessId { get; init; }
    public string Business { get; init; } = "";
    public string Subject { get; init; } = "";
    public string Category { get; init; } = "";
    public string Priority { get; init; } = "";
    public string Status { get; init; } = "";
    public string? Assignee { get; init; }
    public int? AssigneeUserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset LastActivityAt { get; init; }
    public DateTimeOffset DueAt { get; init; }
    public DateTimeOffset? EscalatedAt { get; init; }
}

// Money between the platform and its customers, for the platform's own billing team.
public sealed class PlatformMoney(NestStayDbContext db, PlatformWork work, ITenantContext tenant)
{
    public IQueryable<SubscriptionInvoiceRow> Invoices(ListQuery query)
    {
        var rows = from i in db.SubscriptionInvoices.IgnoreQueryFilters().AsNoTracking() join t in db.Tenants on i.TenantId equals t.Id
                   select new SubscriptionInvoiceRow { Id = i.Id, BusinessId = t.Id, Business = t.Name, Number = i.Number, Status = i.Status, Purpose = i.Purpose, PlanName = i.PlanName, Cycle = i.Cycle, Total = i.Total, DueOn = i.DueOn, CreatedAt = i.CreatedAt, PaidAt = i.PaidAt };
        var today = Clock.Today;
        if (query.Status is { Length: > 0 } status) rows = status == "Overdue" ? rows.Where(i => i.Status == "Open" && i.DueOn < today) : rows.Where(i => i.Status == status);
        if (query.Term is { } term) rows = rows.Where(i => i.Business.ToLower().Contains(term) || i.Number.ToLower().Contains(term));
        return rows.OrderByDescending(i => i.Id);
    }

    public IQueryable<SubscriptionPaymentRow> Payments(ListQuery query)
    {
        var rows = from p in db.SubscriptionPayments.IgnoreQueryFilters().AsNoTracking() join t in db.Tenants on p.TenantId equals t.Id join i in db.SubscriptionInvoices.IgnoreQueryFilters() on p.InvoiceId equals i.Id
                   select new SubscriptionPaymentRow { Id = p.Id, BusinessId = t.Id, Business = t.Name, Invoice = i.Number, Amount = p.Amount, Status = p.Status, Method = p.Method, Reference = p.Reference, Problem = p.Problem, CreatedAt = p.CreatedAt };
        if (query.Status is { Length: > 0 } status) rows = rows.Where(p => p.Status == status);
        if (query.Term is { } term) rows = rows.Where(p => p.Business.ToLower().Contains(term) || p.Invoice.ToLower().Contains(term) || p.Reference.ToLower().Contains(term));
        return rows.OrderByDescending(p => p.Id);
    }

    public Task Record(int business, int invoice, OfflinePayment input, CancellationToken ct) => work.In(business, "Record subscription payment", (services, _) => services.GetRequiredService<SubscriptionBilling>().RecordOffline(invoice, input, ct), ct);
    public Task Void(int business, int invoice, CancellationToken ct) => work.In(business, "Cancel subscription invoice", (services, _) => services.GetRequiredService<SubscriptionBilling>().Void(invoice, ct), ct);
    public Task Credit(int business, CreditInput input, CancellationToken ct) => work.In(business, "Adjust credit", async (services, _) =>
        services.GetRequiredService<SubscriptionBilling>().Credit(input.Amount, input.Reason, await services.GetRequiredService<SubscriptionService>().Balance(ct), tenant.UserId), ct);

    // Written down and committed first. The provider is asked afterwards, and asked again by the scheduler if it did not answer.
    public async Task<object> Refund(int business, int payment, RefundInput input, string? key, CancellationToken ct)
    {
        var id = await work.In(business, "Refund subscription payment", (services, _) => services.GetRequiredService<SubscriptionBilling>().StartRefund(payment, input, key, tenant.UserId, ct), ct);
        await using var inside = work.Look(business);
        return await inside.ServiceProvider.GetRequiredService<SubscriptionBilling>().SendRefund(id, ct);
    }

    public async Task<(byte[] Content, string Name)> InvoicePdf(int business, int invoice, CancellationToken ct)
    {
        await using var inside = work.Look(business);
        return await inside.ServiceProvider.GetRequiredService<SubscriptionBilling>().InvoicePdf(invoice, ct);
    }
}

// The support team's desk: every customer's tickets in one list. Work on a ticket happens inside that customer's workspace.
public sealed class PlatformTickets(NestStayDbContext db, PlatformWork work, ITenantContext tenant)
{
    async Task<TicketAuthor> Me(CancellationToken ct) => new(tenant.UserId, await db.Users.Where(u => u.Id == tenant.UserId).Select(u => u.Name).SingleAsync(ct), true);

    public IQueryable<PlatformTicketRow> List(ListQuery query, string? priority, bool mine)
    {
        var (now, me) = (DateTimeOffset.UtcNow, tenant.UserId);
        var rows = from t in db.SupportTickets.IgnoreQueryFilters().AsNoTracking() join b in db.Tenants on t.TenantId equals b.Id
                   select new PlatformTicketRow { Id = t.Id, BusinessId = b.Id, Business = b.Name, Subject = t.Subject, Category = t.Category, Priority = t.Priority, Status = t.Status, AssigneeUserId = t.AssigneeUserId, Assignee = db.Users.Where(u => u.Id == t.AssigneeUserId).Select(u => u.Name).FirstOrDefault(), CreatedAt = t.CreatedAt, LastActivityAt = t.LastActivityAt, DueAt = t.DueAt, EscalatedAt = t.EscalatedAt };
        rows = query.Status switch
        {
            null or "" => rows, "Unfinished" => rows.Where(t => t.Status != "Resolved" && t.Status != "Closed"), "Escalated" => rows.Where(t => t.EscalatedAt != null && t.Status != "Resolved" && t.Status != "Closed"),
            "Overdue" => rows.Where(t => t.DueAt < now && (t.Status == "Open" || t.Status == "Assigned" || t.Status == "In progress")), var status => rows.Where(t => t.Status == status)
        };
        if (!string.IsNullOrEmpty(priority)) rows = rows.Where(t => t.Priority == priority);
        if (mine) rows = rows.Where(t => t.AssigneeUserId == me);
        if (query.Term is { } term) rows = rows.Where(t => t.Subject.ToLower().Contains(term) || t.Business.ToLower().Contains(term));
        return rows.OrderByDescending(t => t.LastActivityAt).ThenByDescending(t => t.Id);
    }

    public async Task<object> Get(int business, int id, CancellationToken ct)
    {
        await using var inside = work.Look(business);
        return new { business = await db.Tenants.Where(t => t.Id == business).Select(t => new { t.Id, t.Name }).SingleOrDefaultAsync(ct), ticket = await inside.ServiceProvider.GetRequiredService<SupportService>().Get(id, true, ct) };
    }

    public async Task<object> Reply(int business, int id, TicketReply input, CancellationToken ct)
    {
        var me = await Me(ct);
        // The owner reads the reply itself. An internal note must not be hinted at in their log.
        return new { id = await work.In(business, input.Internal ? "Add internal note" : "Reply to ticket", async (services, _) => (await services.GetRequiredService<SupportService>().Reply(id, input, me, ct), $"Ticket {id}"), ct, tellOwner: false) };
    }

    public async Task Change(int business, int id, TicketChange input, CancellationToken ct)
    {
        var me = await Me(ct);
        await work.In(business, "Change ticket", async (services, _) => $"Ticket {id}: {await services.GetRequiredService<SupportService>().Change(id, input, me, ct)}", ct, tellOwner: false);
    }

    public async Task<object> Attach(int business, int id, int message, IFormFile? file, CancellationToken ct)
    {
        var me = await Me(ct);
        await using var inside = work.Look(business);
        return await inside.ServiceProvider.GetRequiredService<SupportService>().Attach(id, message, file, me, ct);
    }

    public async Task<(byte[] Content, string Type, string Name)> File(int business, int id, int file, CancellationToken ct)
    {
        await using var inside = work.Look(business);
        return await inside.ServiceProvider.GetRequiredService<SupportService>().File(id, file, true, ct);
    }
}
