using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Automation;
using NestStay.Api.Modules.Bookings;
using NestStay.Api.Modules.Properties;
using NestStay.Api.Modules.Residents;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Onboarding;

using Onboarding = NestStay.Domain.Onboarding;

// The staff side of registration: invite, review, give a bed, admit.
public sealed class OnboardingService(NestStayDbContext db, ITenantContext tenant, ResidentService residents, IMailSender mail, IWhatsAppProvider whatsApp, IConfiguration config, FileStore files, AfterCommit afterCommit, AuditScope audit, ILogger<OnboardingService> logger)
{
    public static readonly string[] Finished = ["Checked in", "Rejected", "Cancelled"];
    public static readonly string[] Waiting = ["Invited", "Changes requested"];

    async Task<Onboarding> Find(int id) => await db.Onboardings.SingleOrDefaultAsync(o => o.Id == id) ?? throw ApiException.NotFound("Registration not found.");

    void Log(Onboarding item, string note) => db.OnboardingEvents.Add(new OnboardingEvent { OnboardingId = item.Id, Status = item.Status, Note = note.Length > 500 ? note[..500] : note, UserId = tenant.UserId == 0 ? null : tenant.UserId });

    public static string Link(IConfiguration config, string token) => $"{AppLinks.Origin(config) ?? "http://localhost:5173"}/#/join/{token}";

    public IQueryable<OnboardingRow> List(ListQuery query)
    {
        var now = DateTimeOffset.UtcNow;
        var source = db.Onboardings.AsNoTracking();
        if (query.PropertyId is { } property) source = source.Where(o => o.PropertyId == property);
        if (query.Term is { } term) source = source.Where(o => o.Name.ToLower().Contains(term) || o.Phone.Contains(term) || o.Email.ToLower().Contains(term));
        source = query.Status switch
        {
            null or "" => source,
            "Expired" => source.Where(o => Waiting.Contains(o.Status) && o.ExpiresAt <= now),
            "To review" => source.Where(o => o.Status == "Submitted" || o.Status == "Under review"),
            "Invited" or "Changes requested" => source.Where(o => o.Status == query.Status && o.ExpiresAt > now),
            var status => source.Where(o => o.Status == status)
        };
        var rows = source.Select(o => new OnboardingRow
        {
            Id = o.Id, Name = o.Name, Phone = o.Phone, Email = o.Email, PropertyId = o.PropertyId, Property = db.Properties.Where(p => p.Id == o.PropertyId).Select(p => p.Name).FirstOrDefault(), JoiningOn = o.JoiningOn, RoomPreference = o.RoomPreference,
            Status = Waiting.Contains(o.Status) && o.ExpiresAt <= now ? "Expired" : o.Status, ExpiresAt = o.ExpiresAt, SubmittedAt = o.SubmittedAt, CreatedAt = o.CreatedAt, ResidentId = o.ResidentId,
            PendingDocuments = db.OnboardingDocuments.Count(d => d.OnboardingId == o.Id && d.Status == "Pending")
        });
        return query.Sort switch
        {
            "name" => rows.By(o => o.Name, query.Descending).ThenByDescending(o => o.Id),
            "joiningOn" => rows.By(o => o.JoiningOn, query.Descending).ThenByDescending(o => o.Id),
            "status" => rows.By(o => o.Status, query.Descending).ThenByDescending(o => o.Id),
            _ => rows.OrderByDescending(o => o.Id)
        };
    }

    public async Task<object> Get(int id)
    {
        var o = await Find(id);
        var kinds = await db.AllDocumentKinds();
        var documents = await db.OnboardingDocuments.AsNoTracking().Where(d => d.OnboardingId == id).OrderBy(d => d.Id).Select(d => new { d.Id, d.DocumentType, d.FileName, d.ContentType, d.SizeBytes, d.Status, d.Note, d.CreatedAt }).ToListAsync();
        var phone = BookingService.PhoneKey(o.Phone);
        var (email, now) = (o.Email.ToLowerInvariant(), DateTimeOffset.UtcNow);
        // Someone already living here, or registering twice.
        var people = await db.Residents.AsNoTracking().Where(r => r.Id != o.ResidentId && r.Status == "Active" && (phone.Length == 10 && r.Phone.Replace(" ", "").Replace("-", "").EndsWith(phone) || email != "" && r.Email != null && r.Email.ToLower() == email)).Select(r => new { r.Id, r.Name, Room = r.Room!.Number }).Take(5).ToListAsync();
        return new
        {
            o.Id, o.PropertyId, property = await db.Properties.Where(p => p.Id == o.PropertyId).Select(p => p.Name).FirstOrDefaultAsync(), status = Waiting.Contains(o.Status) && o.ExpiresAt <= now ? "Expired" : o.Status, o.ExpiresAt, o.Name, o.Phone, o.Email, o.DateOfBirth, o.Address, o.Occupation, o.Organization,
            o.EmergencyName, o.EmergencyPhone, o.GuardianName, o.GuardianPhone, o.JoiningOn, o.RoomPreference, o.PolicyAcceptedAt, o.SubmittedAt, o.ReviewNote, o.RoomId, o.Bed, room = await db.Rooms.Where(r => r.Id == o.RoomId).Select(r => r.Number).FirstOrDefaultAsync(), o.ResidentId, o.BookingId,
            // Their own hold, from the booking or given here. It is not free for others, so the list of free beds leaves it out.
            held = await db.BedHolds.Where(h => h.OnboardingId == id || o.BookingId != null && h.RecordId == o.BookingId).OrderByDescending(h => h.OnboardingId == id)
                .Join(db.Rooms, h => h.RoomId, r => r.Id, (h, r) => new { r.Id, r.Number, property = r.Property!.Name, r.Rent, h.Bed }).FirstOrDefaultAsync(),
            documents, required = kinds.Where(k => k.Required).Select(k => new { k.Type, k.Label }), missing = Missing(kinds, documents.Where(d => d.Status == "Verified").Select(d => d.DocumentType)), possibleDuplicates = people,
            events = await (from e in db.OnboardingEvents.AsNoTracking()
                            join u in db.Users on new { e.TenantId, Id = e.UserId } equals new { u.TenantId, Id = (int?)u.Id } into authors
                            from u in authors.DefaultIfEmpty()
                            where e.OnboardingId == id
                            orderby e.Id
                            select new { e.Id, e.Status, e.Note, e.CreatedAt, author = u == null ? "Applicant" : u.Name }).ToListAsync()
        };
    }

    public static string[] Missing(List<DocumentKind> kinds, IEnumerable<string> have) => kinds.Where(k => k.Required).Select(k => k.Type).Except(have).ToArray();

    public async Task<InviteResult> Invite(InviteInput input)
    {
        if (!await db.Properties.AnyAsync(p => p.Id == input.PropertyId && !p.IsArchived)) throw ApiException.Invalid("Choose an active property.");
        if (input.JoiningOn is { } joining && (joining < Clock.Today || joining > Clock.Today.AddDays(365))) throw ApiException.Invalid("Choose a joining date within the next year.");
        if (input.BookingId is { } booking && !await db.Records.AnyAsync(r => r.Id == booking && r.Module == "bookings")) throw ApiException.Invalid("Booking not found.");
        if (input.BookingId is { } linked && await db.Onboardings.AnyAsync(o => o.BookingId == linked && !Finished.Contains(o.Status))) throw ApiException.Conflict("This booking already has a registration in progress.");
        var token = Tokens.New();
        var item = new Onboarding
        {
            PropertyId = input.PropertyId, BookingId = input.BookingId, TokenHash = Tokens.Hash(token), ExpiresAt = DateTimeOffset.UtcNow.AddDays(input.Days), Name = input.Name.Trim(), Phone = input.Phone?.Trim() ?? "", Email = input.Email?.Trim() ?? "", JoiningOn = input.JoiningOn
        };
        db.Onboardings.Add(item);
        await db.SaveChangesAsync();
        Log(item, $"Link valid until {item.ExpiresAt.ToOffset(TimeSpan.FromMinutes(330)):dd MMM yyyy}");
        await db.SaveChangesAsync();
        audit.EntityId = item.Id;
        if (input.WhatsAppConsent) audit.Details = "The guest agreed to receive the link by WhatsApp";
        return Deliver(item, token, input.WhatsAppConsent);
    }

    // A new link. The old one stops working at once.
    public async Task<InviteResult> Renew(int id, int days)
    {
        var item = await Find(id);
        if (!Waiting.Contains(item.Status)) throw ApiException.Conflict("This registration has already been sent in.");
        var token = Tokens.New();
        (item.TokenHash, item.ExpiresAt) = (Tokens.Hash(token), DateTimeOffset.UtcNow.AddDays(days));
        Log(item, "New link created");
        await db.SaveChangesAsync();
        return Deliver(item, token);
    }

    InviteResult Deliver(Onboarding item, string token, bool whatsAppConsent = false)
    {
        var result = new InviteResult { Id = item.Id, Link = Link(config, token), ExpiresAt = item.ExpiresAt };
        if (mail.Configured && item.Email != "") afterCommit.Add(async () =>
        {
            try { result.EmailSent = await mail.Send(item.Email, "Complete your registration", $"{MailText.Greeting(item.Name)}\n\nYour property has invited you to register online. Fill in your details and add your documents here:\n\n{result.Link}\n\nThis link is only for you and expires on {item.ExpiresAt.ToOffset(TimeSpan.FromMinutes(330)):dd MMM yyyy}.", CancellationToken.None); }
            catch (Exception error) { logger.LogWarning(error, "Registration invitation {OnboardingId} could not be emailed", item.Id); }
        });
        // Sent at once and not queued, because the queue keeps its text and this link is a secret.
        if (whatsAppConsent && whatsApp.Configured && whatsApp.Mapped("invitation") && MessageTemplates.Phone(item.Phone) is { } phone) afterCommit.Add(async () =>
        {
            try
            {
                var property = await db.Properties.Where(p => p.Id == item.PropertyId).Select(p => p.Name).SingleAsync();
                var greeting = MailText.Greeting(item.Name);
                var fields = new Dictionary<string, string> { ["name"] = greeting == "Hello," ? "there" : greeting[6..^1], ["property"] = property, ["workspace"] = property, ["detail"] = $"Register by {item.ExpiresAt.ToOffset(TimeSpan.FromMinutes(330)):dd MMM yyyy}.", ["link"] = result.Link };
                result.WhatsAppSent = (await whatsApp.Send(new NotificationDelivery { Template = "invitation", Channel = "WhatsApp", Recipient = phone, ParametersJson = System.Text.Json.JsonSerializer.Serialize(fields) }, CancellationToken.None)).Accepted;
            }
            catch (Exception error) { logger.LogWarning("Registration invitation {OnboardingId} could not be sent by WhatsApp ({Failure})", item.Id, error.GetType().Name); }
        });
        return result;
    }

    static void Reviewable(Onboarding item) { if (item.Status is not ("Submitted" or "Under review")) throw ApiException.Conflict($"This registration is {item.Status.ToLowerInvariant()}."); }

    public async Task VerifyDocument(int id, int documentId, DocumentVerification input)
    {
        var item = await Find(id);
        Reviewable(item);
        if (input.Status is not ("Verified" or "Rejected")) throw ApiException.Invalid("Choose Verified or Rejected.");
        if (input.Status == "Rejected" && string.IsNullOrWhiteSpace(input.Notes)) throw ApiException.Invalid("Give the reason, so the applicant knows what to fix.");
        if (input.Notes?.Length > 400) throw ApiException.Invalid("Use up to 400 characters for the reason.");
        var document = await db.OnboardingDocuments.SingleOrDefaultAsync(d => d.Id == documentId && d.OnboardingId == id) ?? throw ApiException.NotFound("Document not found.");
        (document.Status, document.Note) = (input.Status, input.Notes?.Trim() ?? "");
        item.Status = "Under review";
        Log(item, $"{document.DocumentType} {input.Status.ToLowerInvariant()}. {document.Note}".Trim());
        audit.Details = $"{document.DocumentType}: {input.Status}";
        await db.SaveChangesAsync();
    }

    public async Task Review(int id, ReviewInput input)
    {
        var item = await Find(id);
        var note = input.Note?.Trim() ?? "";
        if (input.Decision == "cancel")
        {
            if (Finished.Contains(item.Status)) throw ApiException.Conflict($"This registration is {item.Status.ToLowerInvariant()}.");
            await db.Release(await db.BedHolds.SingleOrDefaultAsync(h => h.OnboardingId == id));
            (item.Status, item.ExpiresAt) = ("Cancelled", DateTimeOffset.UtcNow);
        }
        else
        {
            Reviewable(item);
            if (input.Decision is "reject" or "changes" && note == "") throw ApiException.Invalid("Write what the applicant needs to know.");
            if (input.Decision == "approve")
            {
                var verified = await db.OnboardingDocuments.Where(d => d.OnboardingId == id && d.Status == "Verified").Select(d => d.DocumentType).ToListAsync();
                if (Missing(await db.AllDocumentKinds(), verified) is { Length: > 0 } missing) throw ApiException.Conflict($"Verify these documents first: {string.Join(", ", missing)}.");
                if (await db.OnboardingDocuments.AnyAsync(d => d.OnboardingId == id && d.Status == "Rejected")) throw ApiException.Conflict("A document was rejected. Ask for changes instead.");
            }
            item.Status = input.Decision switch { "approve" => "Approved", "reject" => "Rejected", "changes" => "Changes requested", "start" => "Under review", _ => throw ApiException.Invalid("Choose a decision.") };
            // Enough time to respond, without bringing back a link that has been replaced.
            if (input.Decision == "changes" && item.ExpiresAt < DateTimeOffset.UtcNow.AddDays(7)) item.ExpiresAt = DateTimeOffset.UtcNow.AddDays(7);
        }
        item.ReviewNote = note;
        Log(item, note);
        audit.Details = item.Status;
        if (item.Status is "Changes requested" or "Approved" or "Rejected" && mail.Configured && item.Email != "")
        {
            var (to, name, status) = (item.Email, item.Name, item.Status);
            var text = status switch { "Approved" => "Your registration has been approved. Your property will confirm your bed and joining date.", "Rejected" => $"Your registration was not accepted.\n\n{note}", _ => $"Your property needs a change before approving your registration:\n\n{note}\n\nOpen the same registration link to update it." };
            afterCommit.Add(async () => { try { await mail.Send(to, "Your registration", $"{MailText.Greeting(name)}\n\n{text}", CancellationToken.None); } catch (Exception error) { logger.LogWarning(error, "Registration {OnboardingId} update could not be emailed", id); } });
        }
        await db.SaveChangesAsync();
    }

    public async Task Allocate(int id, int roomId, int bed)
    {
        var item = await Find(id);
        if (item.Status is not ("Approved" or "Bed allocated")) throw ApiException.Conflict("Approve this registration before giving a bed.");
        await db.Release(await db.BedHolds.SingleOrDefaultAsync(h => h.OnboardingId == id));
        // A bed already held for the same person's booking becomes the registration's.
        if (item.BookingId is { } booking && await db.BedHolds.SingleOrDefaultAsync(h => h.RecordId == booking && h.RoomId == roomId && h.Bed == bed) is { } own) await db.Release(own);
        await db.Hold(new BedHold { TenantId = tenant.TenantId, RoomId = roomId, Bed = bed, Status = "Reserved", Note = item.Name, OnboardingId = id });
        (item.RoomId, item.Bed, item.Status) = (roomId, bed, "Bed allocated");
        item.PropertyId = await db.Rooms.Where(r => r.Id == roomId).Select(r => r.PropertyId).SingleAsync();
        Log(item, $"Room {await db.Rooms.Where(r => r.Id == roomId).Select(r => r.Number).SingleAsync()}, bed {bed}");
        await db.SaveChangesAsync();
    }

    public async Task<AdmissionResult> CheckIn(int id, OnboardingCheckIn input, CancellationToken cancellationToken)
    {
        var item = await Find(id);
        if (item.Status != "Bed allocated" || item.RoomId is not { } room || item.Bed is not { } bed) throw ApiException.Conflict(item.Status == "Checked in" ? "This person has already checked in." : "Give this person a bed first.");
        var advances = item.BookingId is { } booked ? await db.BookingAdvances.Where(a => a.RecordId == booked && a.Status == "Held").ToListAsync(cancellationToken) : [];
        if (input.Deposit < advances.Sum(a => a.Amount)) throw ApiException.Invalid($"The deposit must include the advance of INR {advances.Sum(a => a.Amount):0.00} already paid.");
        await db.Release(await db.BedHolds.SingleOrDefaultAsync(h => h.OnboardingId == id, cancellationToken));
        var result = await residents.Admit(new AdmissionRequest(item.Name, item.Phone, item.Email == "" ? null : item.Email, room, bed, input.JoinedOn, input.Rent, input.Deposit, item.Organization, $"{item.EmergencyName} {item.EmergencyPhone}".Trim(), input.PortalEnabled, PortalMethod: input.PortalMethod, DepositMethod: input.DepositMethod), cancellationToken);
        var resident = await db.Residents.SingleAsync(r => r.Id == result.Id, cancellationToken);
        (resident.DateOfBirth, resident.Address, resident.Occupation, resident.GuardianName, resident.GuardianPhone) = (item.DateOfBirth, item.Address, item.Occupation, item.GuardianName, item.GuardianPhone);
        // The checked documents move to the resident's own vault. The bytes stay where they are and have one owner.
        foreach (var d in await db.OnboardingDocuments.Where(d => d.OnboardingId == id).ToListAsync(cancellationToken))
        {
            var moved = new ResidentDocument { ResidentId = resident.Id, DocumentType = d.DocumentType, FileName = d.FileName, ContentType = d.ContentType, SizeBytes = d.SizeBytes, StorageKey = d.StorageKey, Content = d.Content, Status = d.Status, VerificationNotes = d.Note, VerifiedAt = d.Status == "Pending" ? null : DateTimeOffset.UtcNow, VerifiedByUserId = d.Status == "Pending" ? null : tenant.UserId };
            db.ResidentDocuments.Add(moved);
            await db.SaveChangesAsync(cancellationToken);
            db.DocumentEvents.Add(new DocumentEvent { DocumentId = moved.Id, Status = moved.Status, Note = "From online registration", UserId = tenant.UserId });
            (d.StorageKey, d.Content, d.SizeBytes) = (null, [], 0);
        }
        foreach (var advance in advances) advance.Status = "Applied";
        if (item.BookingId is { } bookingId && await db.Records.SingleOrDefaultAsync(r => r.Id == bookingId && r.Module == "bookings", cancellationToken) is { } record && record.Status != "Checked in")
        {
            await db.Release(await db.BedHolds.SingleOrDefaultAsync(h => h.RecordId == bookingId, cancellationToken));
            db.RecordEvents.Add(new RecordEvent { RecordId = bookingId, Kind = "Stage", FromStatus = record.Status, ToStatus = "Checked in", Note = "Moved in through online registration", UserId = tenant.UserId });
            record.Status = "Checked in";
            if (await db.Bookings.SingleOrDefaultAsync(b => b.RecordId == bookingId, cancellationToken) is { } detail) (detail.ResidentId, detail.ConvertedAt, detail.FollowUpOn) = (resident.Id, DateTimeOffset.UtcNow, null);
        }
        // The link has done its job.
        (item.Status, item.ResidentId, item.ExpiresAt) = ("Checked in", resident.Id, DateTimeOffset.UtcNow);
        Log(item, "Moved in");
        await db.SaveChangesAsync(cancellationToken);
        return result;
    }

    public async Task<(byte[] Content, string Type, string Name)> ReadDocument(int id, int documentId, CancellationToken cancellationToken)
    {
        await Find(id);
        var document = await db.OnboardingDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.Id == documentId && d.OnboardingId == id, cancellationToken) ?? throw ApiException.NotFound("Document not found.");
        if (document.SizeBytes == 0) throw ApiException.NotFound("This document is now in the resident's profile.");
        return (await files.Read(document.StorageKey, document.Content, cancellationToken), document.ContentType, document.FileName);
    }
}

public sealed class OnboardingRow
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string Phone { get; init; } = "";
    public string Email { get; init; } = "";
    public int PropertyId { get; init; }
    public string? Property { get; init; }
    public DateOnly? JoiningOn { get; init; }
    public string RoomPreference { get; init; } = "";
    public string Status { get; init; } = "";
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? SubmittedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public int? ResidentId { get; init; }
    public int PendingDocuments { get; init; }
}
public sealed class InviteResult
{
    public int Id { get; init; }
    public string Link { get; init; } = "";
    public DateTimeOffset ExpiresAt { get; init; }
    public bool EmailSent { get; set; }
    public bool WhatsAppSent { get; set; }
}
public sealed record InviteInput(int PropertyId, [Required, MaxLength(150)] string Name, [MaxLength(30)] string? Phone, [EmailAddress, MaxLength(256)] string? Email, DateOnly? JoiningOn, int? BookingId, [Range(1, 30)] int Days = 7, bool WhatsAppConsent = false);
public sealed record RenewInput([Range(1, 30)] int Days = 7);
public sealed record ReviewInput([Required] string Decision, [MaxLength(500)] string? Note);
public sealed record BedChoice(int RoomId, int Bed);
public sealed record OnboardingCheckIn(DateOnly JoinedOn, decimal? Rent, decimal Deposit, bool PortalEnabled = false, string? PortalMethod = null, [MaxLength(20)] string? DepositMethod = null);
