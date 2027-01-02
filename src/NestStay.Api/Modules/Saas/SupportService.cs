using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record TicketInput([Required, MaxLength(160)] string Subject, [Required, MaxLength(40)] string Category, [Required, MaxLength(16)] string Priority, [Required, MaxLength(4000)] string Message);
public sealed record TicketReply([Required, MaxLength(4000)] string Message, bool Internal = false, bool Waiting = false);
public sealed record TicketChange([MaxLength(24)] string? Status = null, [MaxLength(16)] string? Priority = null, int? AssigneeUserId = null, bool Escalate = false);
public sealed record TicketFeedback([Range(1, 5)] int Rating, [MaxLength(1000)] string? Feedback = null);
public sealed record TicketAuthor(int UserId, string Name, bool Platform);

// Questions and problems that a business sends to NestStay. Both sides use this service inside the customer's own workspace,
// so a ticket, its messages and its files are found only together with the workspace they belong to.
public sealed class SupportService(NestStayDbContext db, ITenantContext tenant, FileStore files, EntitlementService entitlements, PlatformRulesService platform, OwnerNotices notices, AuditScope audit)
{
    public static readonly string[] Categories = ["Getting started", "Billing and plan", "Something is not working", "Data and import", "Account access", "Suggestion", "Other"];
    public static readonly string[] Priorities = ["Low", "Normal", "High", "Urgent"];
    public static readonly string[] Statuses = ["Open", "Assigned", "In progress", "Waiting for customer", "Resolved", "Closed"];
    public const int MaxBytes = 5 * 1024 * 1024, MaxFiles = 10;
    const string FileOwner = "support", HiddenFile = "support-internal";

    async Task<SupportTicket> Find(int id, CancellationToken ct) => await db.SupportTickets.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw ApiException.NotFound("Ticket not found.");

    public async Task<TicketAuthor> Customer(CancellationToken ct) => new(tenant.UserId, await db.Users.Where(u => u.Id == tenant.UserId).Select(u => u.Name).SingleAsync(ct), false);

    async Task<DateTimeOffset> Due(string priority, DateTimeOffset from, CancellationToken ct)
    {
        var rules = await platform.Get(ct);
        double hours = priority switch { "Urgent" => rules.UrgentHours, "High" => rules.HighHours, "Low" => rules.LowHours, _ => rules.NormalHours };
        // Priority support halves the target.
        return from.AddHours(await entitlements.Has(PlanCatalog.PrioritySupport, ct) ? hours / 2 : hours);
    }

    SupportMessage Add(SupportTicket ticket, TicketAuthor? by, string body, bool hidden = false, string kind = "Message")
    {
        ticket.LastActivityAt = DateTimeOffset.UtcNow;
        var message = new SupportMessage { TicketId = ticket.Id, UserId = by?.UserId, Author = by == null ? "NestStay" : by.Platform ? "NestStay support" : by.Name, FromPlatform = by?.Platform ?? true, IsInternal = hidden, Kind = kind, Body = body.Trim() };
        db.SupportMessages.Add(message);
        return message;
    }

    public IQueryable<TicketRow> List(ListQuery query)
    {
        var source = db.SupportTickets.AsNoTracking();
        if (query.Status is { Length: > 0 } status) source = status == "Unfinished" ? source.Where(t => t.Status != "Resolved" && t.Status != "Closed") : source.Where(t => t.Status == status);
        if (query.Term is { } term) source = source.Where(t => t.Subject.ToLower().Contains(term));
        return source.OrderByDescending(t => t.LastActivityAt).ThenByDescending(t => t.Id).Select(t => new TicketRow { Id = t.Id, Subject = t.Subject, Category = t.Category, Priority = t.Priority, Status = t.Status, CreatedAt = t.CreatedAt, LastActivityAt = t.LastActivityAt, DueAt = t.DueAt });
    }

    public async Task<object> Create(TicketInput input, TicketAuthor by, CancellationToken ct)
    {
        if (!Categories.Contains(input.Category) || !Priorities.Contains(input.Priority) || string.IsNullOrWhiteSpace(input.Subject) || string.IsNullOrWhiteSpace(input.Message)) throw ApiException.Invalid("Choose a category and a priority, and describe the problem.");
        if (await db.SupportTickets.CountAsync(t => t.Status != "Resolved" && t.Status != "Closed", ct) >= 50) throw ApiException.Conflict("You have 50 open tickets. Close some of them before adding another.");
        var ticket = new SupportTicket { Subject = input.Subject.Trim(), Category = input.Category, Priority = input.Priority, OpenedByUserId = by.UserId, DueAt = await Due(input.Priority, DateTimeOffset.UtcNow, ct) };
        db.SupportTickets.Add(ticket);
        await db.SaveChangesAsync(ct);
        Add(ticket, by, input.Message);
        await db.SaveChangesAsync(ct);
        (audit.EntityId, audit.Details) = (ticket.Id, ticket.Category);
        return new { ticket.Id };
    }

    // The customer never receives an internal note, its author, or its files.
    public async Task<object> Get(int id, bool forPlatform, CancellationToken ct)
    {
        var ticket = await db.SupportTickets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw ApiException.NotFound("Ticket not found.");
        var messages = await db.SupportMessages.AsNoTracking().Where(m => m.TicketId == id && (forPlatform || !m.IsInternal)).OrderBy(m => m.Id).ToListAsync(ct);
        var ids = messages.Select(m => m.Id).ToList();
        var attached = await db.Attachments.AsNoTracking().Where(a => (a.OwnerType == FileOwner || forPlatform && a.OwnerType == HiddenFile) && ids.Contains(a.OwnerId)).OrderBy(a => a.Id).Select(a => new { a.Id, a.OwnerId, a.FileName, a.ContentType, a.SizeBytes }).ToListAsync(ct);
        return new
        {
            ticket.Id, ticket.Subject, ticket.Category, ticket.Priority, ticket.Status, ticket.CreatedAt, ticket.DueAt, ticket.FirstReplyAt, ticket.ResolvedAt, ticket.ClosedAt, ticket.EscalatedAt, ticket.Reopened, ticket.Rating, ticket.Feedback,
            assigneeUserId = forPlatform ? ticket.AssigneeUserId : null,
            messages = messages.Select(m => new { m.Id, m.Author, m.FromPlatform, m.IsInternal, m.Kind, m.Body, m.CreatedAt, files = attached.Where(a => a.OwnerId == m.Id).Select(a => new { a.Id, a.FileName, a.ContentType, a.SizeBytes }) })
        };
    }

    public async Task<int> Reply(int id, TicketReply input, TicketAuthor by, CancellationToken ct)
    {
        var ticket = await Find(id, ct);
        if (string.IsNullOrWhiteSpace(input.Message)) throw ApiException.Invalid("Write a message.");
        if (ticket.Status == "Closed") throw ApiException.Conflict("This ticket is closed. Open it again to continue.");
        if (input.Internal && !by.Platform) throw ApiException.Forbidden("Only the support team can write internal notes.");
        var message = Add(ticket, by, input.Message, input.Internal);
        if (by.Platform && !input.Internal)
        {
            ticket.FirstReplyAt ??= DateTimeOffset.UtcNow;
            if (input.Waiting) ticket.Status = "Waiting for customer";
            else if (ticket.Status is "Open" or "Assigned") ticket.Status = "In progress";
        }
        else if (!by.Platform)
        {
            if (ticket.Status == "Resolved") Reopen(ticket);
            else if (ticket.Status == "Waiting for customer") ticket.Status = ticket.AssigneeUserId == null ? "Open" : "In progress";
        }
        await db.SaveChangesAsync(ct);
        if (by.Platform && !input.Internal) { await notices.Tell($"Support replied: {ticket.Subject}", "Open Support to read the answer.", $"ticket:{message.Id}", "Support", ct: ct); await db.SaveChangesAsync(ct); }
        return message.Id;
    }

    static void Reopen(SupportTicket ticket) => (ticket.Status, ticket.ResolvedAt, ticket.ClosedAt, ticket.Reopened) = (ticket.AssigneeUserId == null ? "Open" : "In progress", null, null, ticket.Reopened + 1);

    public async Task<object> Attach(int id, int messageId, IFormFile? file, TicketAuthor by, CancellationToken ct)
    {
        await Find(id, ct);
        var message = await db.SupportMessages.AsNoTracking().SingleOrDefaultAsync(m => m.Id == messageId && m.TicketId == id && (by.Platform || !m.IsInternal), ct) ?? throw ApiException.NotFound("Message not found.");
        if (message.FromPlatform != by.Platform) throw ApiException.Forbidden("Add files to your own messages.");
        if (file is not { Length: > 0 and <= MaxBytes }) throw ApiException.Invalid("Choose a JPG, PNG or PDF file up to 5 MB.");
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, ct);
        var bytes = stream.ToArray();
        if (!FileRules.Matches(file.ContentType, bytes)) throw ApiException.Invalid("Choose a JPG, PNG or PDF file up to 5 MB.");
        var (key, inline) = await files.Save(tenant.TenantId, "support", bytes, file.ContentType, ct);
        try
        {
            await using var transaction = await db.BeginExclusive(tenant.TenantId, ct);
            if (await db.Attachments.CountAsync(a => (a.OwnerType == FileOwner || a.OwnerType == HiddenFile) && db.SupportMessages.Any(m => m.Id == a.OwnerId && m.TicketId == id), ct) >= MaxFiles) throw ApiException.Conflict($"A ticket can have up to {MaxFiles} files.");
            var saved = new Attachment { OwnerType = message.IsInternal ? HiddenFile : FileOwner, OwnerId = messageId, FileName = FileRules.SafeName(file.FileName, file.ContentType), ContentType = file.ContentType, SizeBytes = bytes.Length, StorageKey = key, Content = inline, UploadedByUserId = by.Platform ? null : by.UserId };
            db.Attachments.Add(saved);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new { saved.Id, saved.FileName, saved.SizeBytes };
        }
        catch { await files.Discard(key); throw; }
    }

    public async Task<(byte[] Content, string Type, string Name)> File(int id, int fileId, bool forPlatform, CancellationToken ct)
    {
        var file = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == fileId && (a.OwnerType == FileOwner || forPlatform && a.OwnerType == HiddenFile) && db.SupportMessages.Any(m => m.Id == a.OwnerId && m.TicketId == id), ct) ?? throw ApiException.NotFound("File not found.");
        return (await files.Read(file.StorageKey, file.Content, ct), file.ContentType, file.FileName);
    }

    // For the customer: close what is solved, or open it again.
    public async Task Close(int id, TicketAuthor by, CancellationToken ct)
    {
        var ticket = await Find(id, ct);
        if (ticket.Status == "Closed") throw ApiException.Conflict("This ticket is already closed.");
        var now = DateTimeOffset.UtcNow;
        (ticket.Status, ticket.ClosedAt, ticket.ResolvedAt) = ("Closed", now, ticket.ResolvedAt ?? now);
        Add(ticket, by, "Closed the ticket.", kind: "Event");
        await db.SaveChangesAsync(ct);
    }

    public async Task Open(int id, TicketAuthor by, CancellationToken ct)
    {
        var ticket = await Find(id, ct);
        if (ticket.Status is not ("Resolved" or "Closed")) throw ApiException.Conflict("This ticket is still open.");
        if (ticket.ClosedAt < DateTimeOffset.UtcNow.AddDays(-30)) throw ApiException.Conflict("This ticket closed more than 30 days ago. Make a new one.");
        Reopen(ticket);
        ticket.DueAt = await Due(ticket.Priority, DateTimeOffset.UtcNow, ct);
        Add(ticket, by, "Opened the ticket again.", kind: "Event");
        await db.SaveChangesAsync(ct);
    }

    public async Task Rate(int id, TicketFeedback input, CancellationToken ct)
    {
        var ticket = await Find(id, ct);
        if (ticket.Status is not ("Resolved" or "Closed")) throw ApiException.Conflict("You can rate a ticket after it is solved.");
        (ticket.Rating, ticket.Feedback) = (input.Rating, input.Feedback?.Trim() ?? "");
        await db.SaveChangesAsync(ct);
    }

    // For the support team.
    static readonly Dictionary<string, string[]> Moves = new()
    {
        ["Open"] = ["Assigned", "In progress", "Waiting for customer", "Resolved"], ["Assigned"] = ["In progress", "Waiting for customer", "Resolved"], ["In progress"] = ["Waiting for customer", "Resolved"],
        ["Waiting for customer"] = ["In progress", "Resolved"], ["Resolved"] = ["In progress", "Closed"], ["Closed"] = ["In progress"]
    };

    public async Task<string> Change(int id, TicketChange input, TicketAuthor by, CancellationToken ct)
    {
        var (ticket, now, said, moved) = (await Find(id, ct), DateTimeOffset.UtcNow, new List<string>(), "");
        if (input.AssigneeUserId is { } person && person != ticket.AssigneeUserId)
        {
            var member = await db.Users.Where(u => u.Id == person && (u.Role == "SuperAdmin" || u.Role == "PlatformStaff" && db.PlatformMembers.Any(m => m.UserId == u.Id && ("," + m.Permissions + ",").Contains("," + PlatformPermissions.Support + ",")))).Select(u => u.Name).SingleOrDefaultAsync(ct) ?? throw ApiException.Invalid("Choose someone from the support team.");
            ticket.AssigneeUserId = person;
            if (ticket.Status == "Open") ticket.Status = "Assigned";
            said.Add($"Assigned to {member}");
        }
        if (input.Priority is { Length: > 0 } priority && priority != ticket.Priority)
        {
            if (!Priorities.Contains(priority)) throw ApiException.Invalid("Choose a priority.");
            (ticket.Priority, ticket.DueAt) = (priority, await Due(priority, ticket.CreatedAt, ct));
            said.Add($"Priority {priority}");
        }
        if (input.Escalate && ticket.EscalatedAt == null) { ticket.EscalatedAt = now; said.Add("Escalated"); }
        if (input.Status is { Length: > 0 } status && status != ticket.Status)
        {
            if (!Moves[ticket.Status].Contains(status)) throw ApiException.Conflict($"A ticket that is {ticket.Status.ToLowerInvariant()} cannot become {status.ToLowerInvariant()}.");
            if (status == "Assigned" && ticket.AssigneeUserId == null) throw ApiException.Invalid("Choose who it is assigned to.");
            if (ticket.Status is "Resolved" or "Closed" && status == "In progress") Reopen(ticket);
            ticket.Status = status;
            if (status == "Resolved") ticket.ResolvedAt = now;
            if (status == "Closed") ticket.ClosedAt = now;
            moved = status;
        }
        if (said.Count == 0 && moved == "") throw ApiException.Invalid("Nothing was changed.");
        // Who works on it, and how urgent it is for the team, stays inside. The customer sees the status.
        if (said.Count > 0) Add(ticket, by, string.Join(". ", said) + ".", hidden: true, kind: "Event");
        if (moved != "") { Add(ticket, by, moved + ".", hidden: false, kind: "Event"); said.Add(moved); }
        if (input.Status == "Resolved") await notices.Tell($"Solved: {ticket.Subject}", "Support marked your ticket as solved. If it is not, reply to it and it opens again.", $"ticket-solved:{ticket.Id}:{ticket.Reopened}", "Support", ct: ct);
        await db.SaveChangesAsync(ct);
        return $"Ticket {id}: {string.Join(", ", said)}";
    }
}

public sealed class TicketRow
{
    public int Id { get; init; }
    public string Subject { get; init; } = "";
    public string Category { get; init; } = "";
    public string Priority { get; init; } = "";
    public string Status { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset LastActivityAt { get; init; }
    public DateTimeOffset DueAt { get; init; }
}
