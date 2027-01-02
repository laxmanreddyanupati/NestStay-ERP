using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Files;

namespace NestStay.Api.Modules.Billing;

// Finance staff prepare and record. Anything that reduces what is owed, returns money or undoes an entry is the owner's.
[ApiController, Route("api/billing"), Authorize(Roles = Access.Finance)]
public sealed class BillingRunController(BillingService billing, InvoiceService invoices) : ControllerBase
{
    [HttpPost("preview")] public async Task<IActionResult> Preview(BillingRunRequest input, CancellationToken cancellationToken) => Ok(await billing.Preview(input, cancellationToken));
    [HttpPost("confirm"), Transactional("Generate", "invoices")] public async Task<IActionResult> Confirm(BillingRunRequest input, CancellationToken cancellationToken) => Ok(await billing.Confirm(input, cancellationToken));

    [HttpGet("invoices/{id:int}")] public async Task<IActionResult> Invoice(int id) => Ok(await invoices.Get(id));
    [HttpPost("charges"), Transactional("Charge", "invoices")] public async Task<IActionResult> Charge(ChargeRequest input) => Ok(await invoices.ChargeNow(input, IdempotencyKey.From(Request)));
    [Authorize(Roles = Access.Owners), HttpPost("invoices/{id:int}/credit"), Transactional("Credit note", "invoices")] public async Task<IActionResult> Credit(int id, CreditRequest input) => Ok(await invoices.Credit(id, input));
    [Authorize(Roles = Access.Owners), HttpPost("invoices/{id:int}/cancel"), Transactional("Cancel", "invoices")] public async Task<IActionResult> Cancel(int id, CancelRequest input) => Ok(await invoices.Cancel(id, input));

    [HttpGet("items")] public async Task<IActionResult> Items([FromQuery] ListQuery query) => Ok(await invoices.Items(query.ResidentId, query.PropertyId));
    [HttpPost("items"), Transactional("Create", "billing items")] public async Task<IActionResult> AddItem(BillingItemRequest input) => StatusCode(StatusCodes.Status201Created, await invoices.AddItem(input));
    [HttpPost("items/{id:int}/end"), Transactional("End", "billing items")] public async Task<IActionResult> EndItem(int id, EndItemRequest input) { await invoices.EndItem(id, input.On); return NoContent(); }

    [HttpGet("plans/{id:int}")] public async Task<IActionResult> Plan(int id) => Ok(await invoices.Plan(id));
    [Authorize(Roles = Access.Management), HttpPut("plans/{id:int}"), Transactional("Rent plan", "residents")] public async Task<IActionResult> SavePlan(int id, RentPlanRequest input) => Ok(await invoices.SavePlan(id, input));
    [HttpGet("settings")] public async Task<IActionResult> Settings() => Ok(await invoices.Settings());
    [Authorize(Roles = Access.Owners), HttpPut("settings/{id:int}"), Transactional("Billing settings", "properties")] public async Task<IActionResult> SaveSettings(int id, BillingSettings input) { await invoices.SaveSettings(id, input); return NoContent(); }
}

[ApiController, Route("api/receipts"), Authorize(Roles = Access.Finance)]
public sealed class ReceiptsController(ReceiptService receipts, BillingDocumentService documents) : ControllerBase
{
    [HttpGet] public Task<IActionResult> List([FromQuery] ListQuery query, [FromQuery] string? method, CancellationToken cancellationToken) => receipts.List(query, method).ToResult(query, "receipts", cancellationToken);
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id) => Ok(await receipts.Get(id));

    [HttpPost, Transactional("Create", "receipts")]
    public async Task<IActionResult> Record(ReceiptRequest input)
    {
        var (receipt, created) = await receipts.Record(input, IdempotencyKey.From(Request));
        return created ? Created($"/api/receipts/{receipt.Id}", receipt) : Ok(receipt);
    }

    [HttpGet("{id:int}/pdf")]
    public async Task<IActionResult> Download(int id, CancellationToken cancellationToken)
    {
        var (content, name) = await documents.Money(id, null, cancellationToken);
        return FileRules.Private(Response, content, "application/pdf", name);
    }

    [Authorize(Roles = Access.Owners), HttpPost("{id:int}/reverse"), Transactional("Reverse", "receipts")]
    public async Task<IActionResult> Reverse(int id, ReasonInput input) => Ok(await receipts.Reverse(id, input.Reason));
}

[ApiController, Route("api/accounts"), Authorize(Roles = Access.Finance)]
public sealed class ResidentAccountsController(ResidentLedger ledger, ReceiptService receipts) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => (IActionResult)await ledger.List(query, cancellationToken);
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken) => Ok(await ledger.Account(id, from, to, cancellationToken));

    [HttpGet("{id:int}/statement")]
    public async Task<IActionResult> Statement(int id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken, [FromQuery] string format = "pdf") =>
        Tabular.File(Response, await ledger.Statement(id, from, to, cancellationToken), format, $"NestStay-statement-{id}");

    [HttpPost("{id:int}/apply-advance"), Transactional("Apply advance", "residents")]
    public async Task<IActionResult> ApplyAdvance(int id) => Ok(new { applied = await receipts.ApplyAdvance(id) });
}

[ApiController, Route("api/deposits"), Authorize(Roles = Access.Finance)]
public sealed class DepositsController(DepositService deposits) : ControllerBase
{
    [HttpGet] public Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => deposits.Rows(query).ToResult(query, "deposits", cancellationToken);
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id) => Ok(await deposits.Summary(id));
    [HttpPost("{id:int}/collect"), Transactional("Collect", "deposits")] public async Task<IActionResult> Collect(int id, DepositCollection input) { await deposits.Collect(id, input, IdempotencyKey.From(Request)); return Ok(await deposits.Summary(id)); }
    [Authorize(Roles = Access.Owners), HttpPost("{id:int}/deduct"), Transactional("Deduct", "deposits")] public async Task<IActionResult> Deduct(int id, DeductionRequest input) => Ok(await deposits.Deduct(id, input, IdempotencyKey.From(Request)));
    [Authorize(Roles = Access.Owners), HttpPost("{id:int}/pay-dues"), Transactional("Use for dues", "deposits")] public async Task<IActionResult> PayDues(int id, DeductionRequest input) => Ok(await deposits.PayDues(id, input.Amount, input.Reason));
    [Authorize(Roles = Access.Owners), HttpPost("entries/{id:int}/reverse"), Transactional("Reverse", "deposits")] public async Task<IActionResult> Reverse(int id, ReasonInput input) => Ok(await deposits.Reverse(id, input.Reason));
}

[ApiController, Route("api/refunds"), Authorize(Roles = Access.Finance)]
public sealed class RefundsController(RefundService refunds) : ControllerBase
{
    [HttpGet] public Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => refunds.List(query).ToResult(query, "refunds", cancellationToken);
    [HttpPost, Transactional("Request", "refunds")] public async Task<IActionResult> Ask(RefundRequest input) => StatusCode(StatusCodes.Status201Created, await refunds.Request(input, IdempotencyKey.From(Request)));
    [Authorize(Roles = Access.Owners), HttpPost("{id:int}/approve"), Transactional("Approve", "refunds")] public async Task<IActionResult> Approve(int id) => Ok(await refunds.Decide(id, "approve", null));
    [Authorize(Roles = Access.Owners), HttpPost("{id:int}/reject"), Transactional("Reject", "refunds")] public async Task<IActionResult> Reject(int id, ReasonInput input) => Ok(await refunds.Decide(id, "reject", input.Reason));
    [HttpPost("{id:int}/cancel"), Transactional("Cancel", "refunds")] public async Task<IActionResult> Cancel(int id) => Ok(await refunds.Decide(id, "cancel", null));
    [HttpPost("{id:int}/pay"), Transactional("Pay", "refunds")] public async Task<IActionResult> Pay(int id, RefundPayment input) => Ok(await refunds.Pay(id, input));
}

[ApiController, Route("api/settlements"), Authorize(Roles = Access.Finance)]
public sealed class SettlementsController(SettlementService settlements) : ControllerBase
{
    [HttpGet] public Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => settlements.List(query).ToResult(query, "settlements", cancellationToken);
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => Ok(await settlements.Get(id, cancellationToken));
    [HttpPost("preview")] public async Task<IActionResult> Preview(SettlementInput input, CancellationToken cancellationToken) => Ok(await settlements.Preview(input, cancellationToken));
    [HttpPost, Transactional("Prepare", "settlements")] public async Task<IActionResult> Prepare(SettlementInput input, CancellationToken cancellationToken) => Ok(await settlements.Prepare(input, cancellationToken));
    [Authorize(Roles = Access.Owners), HttpPost("{id:int}/approve"), Transactional("Approve", "settlements")] public async Task<IActionResult> Approve(int id, SettlementApproval input, CancellationToken cancellationToken) => Ok(await settlements.Approve(id, input, cancellationToken));
    [Authorize(Roles = Access.Management), HttpPost("{id:int}/complete"), Transactional("Complete", "settlements")] public async Task<IActionResult> Complete(int id, SettlementCompletion input, CancellationToken cancellationToken) => Ok(await settlements.Complete(id, input, cancellationToken));
    [HttpPost("{id:int}/cancel"), Transactional("Cancel", "settlements")] public async Task<IActionResult> Cancel(int id, ReasonInput input) { await settlements.Cancel(id, input.Reason); return NoContent(); }

    [HttpGet("{id:int}/pdf")]
    public async Task<IActionResult> Statement(int id, CancellationToken cancellationToken)
    {
        var (content, name) = await settlements.Statement(id, null, cancellationToken);
        return FileRules.Private(Response, content, "application/pdf", name);
    }
}

[ApiController, Route("api/meters"), Authorize(Roles = Access.Finance)]
public sealed class MetersController(MeterService meters, FinanceFiles files) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> List([FromQuery] int? propertyId, [FromQuery] bool archived = false) => Ok(await meters.List(propertyId, archived));
    [HttpGet("rooms")] public async Task<IActionResult> Rooms([FromQuery] int propertyId) => Ok(await meters.Rooms(propertyId));
    [HttpPost, Transactional("Create", "meters")] public async Task<IActionResult> Create(MeterRequest input) => StatusCode(StatusCodes.Status201Created, await meters.Save(input, null));
    [HttpPut("{id:int}"), Transactional("Edit", "meters")] public async Task<IActionResult> Edit(int id, MeterRequest input) => Ok(await meters.Save(input, id));

    [HttpGet("readings")] public Task<IActionResult> Readings([FromQuery] ListQuery query, [FromQuery] int? meterId, CancellationToken cancellationToken) => meters.Readings(query, meterId).ToResult(query, "meter-readings", cancellationToken);
    [HttpPost("readings/check")] public async Task<IActionResult> Check(ReadingsRequest input, CancellationToken cancellationToken) => Ok(await meters.Check(input, cancellationToken));
    [HttpPost("readings"), Transactional("Record", "meter readings")] public async Task<IActionResult> Record(ReadingsRequest input, CancellationToken cancellationToken) => StatusCode(StatusCodes.Status201Created, await meters.Record(input, cancellationToken));
    [HttpPost("readings/{id:int}/cancel"), Transactional("Cancel", "meter readings")] public async Task<IActionResult> Cancel(int id, ReasonInput input) { await meters.Cancel(id, input.Reason); return NoContent(); }

    [HttpPost("readings/{id:int}/photos"), Transactional("Add photo", "meter readings"), RequestSizeLimit(FinanceFiles.MaxBytes + 1024 * 1024)]
    public async Task<IActionResult> AddPhoto(int id, IFormFile? file, CancellationToken cancellationToken) => StatusCode(StatusCodes.Status201Created, await files.Add(FinanceFiles.Meter, id, file, cancellationToken));
    [HttpGet("readings/{id:int}/photos")] public async Task<IActionResult> Photos(int id, CancellationToken cancellationToken) => Ok(await files.List(FinanceFiles.Meter, id, cancellationToken));
    [HttpGet("readings/{id:int}/photos/{photoId:int}")]
    public async Task<IActionResult> Photo(int id, int photoId, CancellationToken cancellationToken)
    {
        var (content, type, name) = await files.Read(FinanceFiles.Meter, id, photoId, cancellationToken);
        return FileRules.Private(Response, content, type, name);
    }

    [HttpGet("bill")] public async Task<IActionResult> Preview([FromQuery] int? propertyId, CancellationToken cancellationToken) => Ok(await meters.Preview(propertyId, cancellationToken));
    [HttpPost("bill"), Transactional("Bill", "meter readings")] public async Task<IActionResult> Bill(ElectricityRun input, CancellationToken cancellationToken) => Ok(await meters.Bill(input, cancellationToken));
}
