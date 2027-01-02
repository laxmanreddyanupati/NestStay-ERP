using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Files;

namespace NestStay.Api.Modules.Billing;

[ApiController, Route("api"), Authorize(Roles = Access.Finance)]
public sealed class BillingController(BillingService billing, ReceiptService receipts, BillingDocumentService documents) : ControllerBase
{
    [HttpGet("invoices")]
    public Task<IActionResult> Invoices([FromQuery] InvoiceQuery query, CancellationToken cancellationToken) => billing.Invoices(query).ToResult(query, "invoices", cancellationToken);

    [HttpPost("invoices/generate"), Transactional("Generate", "invoices")]
    public async Task<IActionResult> Generate(InvoiceRequest input) => Ok(new { added = await billing.Generate(input) });

    [HttpGet("invoices/{id:int}/pdf")]
    public async Task<IActionResult> InvoicePdf(int id, CancellationToken cancellationToken)
    {
        var (content, name) = await documents.Invoice(id, null, cancellationToken);
        return FileRules.Private(Response, content, "application/pdf", name);
    }

    [HttpGet("payments")]
    public Task<IActionResult> Payments([FromQuery] ListQuery query, CancellationToken cancellationToken) => billing.Payments(query).ToResult(query, "payments", cancellationToken);

    [HttpPost("payments"), Transactional("Create", "payments")]
    public async Task<IActionResult> Record(PaymentRequest input)
    {
        var (payment, created) = await receipts.Pay(input, IdempotencyKey.From(Request));
        return created ? Created($"/api/payments/{payment.Id}", payment) : Ok(payment);
    }

    [HttpGet("payments/{id:int}/receipt")]
    public async Task<IActionResult> Receipt(int id, CancellationToken cancellationToken)
    {
        var (content, name) = await documents.Receipt(id, null, cancellationToken);
        return FileRules.Private(Response, content, "application/pdf", name);
    }

    [HttpGet("ledger")]
    public Task<IActionResult> Ledger([FromQuery] ListQuery query, CancellationToken cancellationToken) => billing.Ledger(query).ToResult(query, "ledger", cancellationToken);

    [HttpGet("reports/summary")]
    public async Task<IActionResult> Summary([FromQuery] ListQuery query) => Ok(await billing.Summary(query));
}
