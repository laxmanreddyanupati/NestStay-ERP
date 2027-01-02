using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Files;
using NestStay.Api.Modules.Billing;
using NestStay.Api.Modules.Insights;

namespace NestStay.Api.Modules.Operations;

// Who uses which part of operations. The services check the module and the property on top of this.
static class Teams
{
    public const string Supervisors = Access.Management + ",Warden", Stock = Access.Management + ",KitchenManager,MaintenanceStaff", Assets = Access.Management + ",MaintenanceStaff,Warden", Kitchen = Access.Management + ",KitchenManager";
    public const string Laundry = Access.Management + ",Receptionist,HousekeepingStaff,Warden", Gate = Access.Management + ",SecurityStaff,Warden,Receptionist";
    public const long Upload = FinanceFiles.MaxBytes + 1024 * 1024;
}

// The files kept with one entry, the same way for every kind.
public abstract class FilesController(FinanceFiles files) : ControllerBase
{
    protected async Task<IActionResult> Keep(string kind, int id, IFormFile? file, string? stage, CancellationToken cancellationToken) => StatusCode(StatusCodes.Status201Created, await files.Add(kind, id, file, cancellationToken, stage));
    protected async Task<IActionResult> Show(string kind, int id, int fileId, CancellationToken cancellationToken)
    {
        var (content, type, name) = await files.Read(kind, id, fileId, cancellationToken);
        return FileRules.Private(Response, content, type, name);
    }
}

[ApiController, Route("api/work"), Authorize(Roles = Access.Staff)]
public sealed class WorkController(WorkService work, MaintenanceService maintenance, Crew crew, FinanceFiles files) : FilesController(files)
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] WorkQuery query, CancellationToken cancellationToken)
    {
        query.Page ??= 1;
        var page = await work.Rows(query).ToPage(query, cancellationToken);
        return Ok(new { page.Page, page.PageSize, page.Total, items = page.Items.Select(work.View) });
    }
    [HttpGet("summary")] public async Task<IActionResult> Summary(int? propertyId, CancellationToken cancellationToken) => Ok(await work.Summary(propertyId, cancellationToken));
    [HttpGet("people")] public async Task<IActionResult> People(int? propertyId, string? module) => Ok(await crew.People(propertyId, module ?? "tasks"));
    [HttpGet("calendar")] public async Task<IActionResult> Calendar(string? module, int? propertyId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken) => Ok(await work.Calendar(module ?? "tasks", propertyId, from ?? Clock.Today, to ?? Clock.Today.AddDays(6), cancellationToken));
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id) => Ok(await work.Get(id));
    [Authorize(Roles = Teams.Supervisors), HttpPost("assign"), Transactional("Assign", "tasks")] public async Task<IActionResult> Assign(WorkAssignment input) => Ok(await work.Assign(input, maintenance));
    [Authorize(Roles = Teams.Supervisors), HttpPut("{id:int}/plan"), Transactional("Plan", "tasks")] public async Task<IActionResult> Plan(int id, WorkPlan input) => Ok(await work.Plan(id, input));
    [HttpPost("{id:int}/check"), Transactional("Checklist", "tasks")] public async Task<IActionResult> Check(int id, CheckTick input) => Ok(await work.Tick(id, input));
    [HttpGet("{id:int}/costs")] public async Task<IActionResult> Costs(int id) => Ok(await work.Costs(id));
    [HttpPost("{id:int}/costs"), Transactional("Add cost", "tasks")] public async Task<IActionResult> AddCost(int id, CostEntry input) => Ok(await work.Cost(id, input, IdempotencyKey.From(Request)));
    [HttpPost("{id:int}/supplies"), Transactional("Use supplies", "tasks")] public async Task<IActionResult> Supplies(int id, StockUse input) => Ok(await work.Supplies(id, input, IdempotencyKey.From(Request)));
    [HttpPost("{id:int}/photos"), Transactional("Add photo", "tasks"), RequestSizeLimit(Teams.Upload)]
    public async Task<IActionResult> AddPhoto(int id, IFormFile? file, [FromQuery] string? stage, CancellationToken cancellationToken) { await work.Check(id); return await Keep(FinanceFiles.Work, id, file, stage, cancellationToken); }
    [HttpGet("{id:int}/photos/{fileId:int}")]
    public async Task<IActionResult> Photo(int id, int fileId, CancellationToken cancellationToken) { await work.Check(id); return await Show(FinanceFiles.Work, id, fileId, cancellationToken); }
}

[ApiController, Route("api/schedules"), Authorize(Roles = Teams.Supervisors)]
public sealed class SchedulesController(WorkService work) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] ListQuery query, string? module, CancellationToken cancellationToken)
    {
        if (query.Format is { Length: > 0 }) return await work.Schedules(query, module).ToResult(query, "schedules", cancellationToken);
        query.Page ??= 1;
        var page = await work.Schedules(query, module).ToPage(query, cancellationToken);
        return Ok(new { page.Page, page.PageSize, page.Total, items = page.Items.Select(s => new { s.Id, s.PropertyId, s.Property, s.Module, s.Title, s.Category, s.Area, s.AssetId, s.Asset, s.RoomId, s.Room, s.EveryRoom, s.Frequency, s.Interval, s.NextOn, s.LastOn, s.EndsOn, s.LeadDays, s.DueHour, s.Priority, s.AssigneeUserId, s.Assignee, s.VendorId, checklist = WorkService.Checklist(s.ChecklistJson).Select(c => c.Text), s.EstimatedCost, s.RequiresPhoto, s.RequiresApproval, s.ProfessionalOnly, s.IsActive }) });
    }
    [HttpPost, Transactional("Create", "schedules")] public async Task<IActionResult> Create(ScheduleRequest input) => StatusCode(StatusCodes.Status201Created, await work.SaveSchedule(input, null));
    [HttpPut("{id:int}"), Transactional("Edit", "schedules")] public async Task<IActionResult> Update(int id, ScheduleRequest input) => Ok(await work.SaveSchedule(input, id));
    [HttpPost("{id:int}/active"), Transactional("Pause", "schedules")] public async Task<IActionResult> Active(int id, Switch input) { await work.Pause(id, input.On); return NoContent(); }
    [Authorize(Roles = Access.Management), HttpPost("cleaning-plan"), Transactional("Create cleaning plan", "schedules")] public async Task<IActionResult> CleaningPlan(PropertyChoice input) => Ok(await work.CleaningPlan(input.PropertyId));
    // Creates what is due now instead of waiting for the next automatic run.
    [HttpPost("generate"), Transactional("Create tasks", "schedules")] public async Task<IActionResult> Generate(PropertyChoice input, CancellationToken cancellationToken) => Ok(new { created = await work.Generate(WorkService.Checked, cancellationToken, input.PropertyId == 0 ? null : input.PropertyId) });
}
public sealed record Switch(bool On);
public sealed record PropertyChoice(int PropertyId);

[ApiController, Route("api/operations")]
public sealed class OperationsController(RulesService rules, OperationsReports reports) : ControllerBase
{
    // The lists the forms offer, so that no screen keeps its own copy.
    [Authorize(Roles = Access.Staff), HttpGet("choices")] public IActionResult Choices() => Ok(new { complaints = MaintenanceService.Categories, priorities = WorkService.Priorities, assets = AssetService.Categories, conditions = AssetService.Conditions, stock = StockService.Categories, laundry = LaundryService.Categories });
    [Authorize(Roles = Access.Staff), HttpGet("rules/{propertyId:int}")] public async Task<IActionResult> Rules(int propertyId) => Ok(await rules.Get(propertyId));
    [Authorize(Roles = Access.Management), HttpPut("rules/{propertyId:int}"), Transactional("Edit rules", "properties")] public async Task<IActionResult> SaveRules(int propertyId, HouseRules input) => Ok(await rules.Save(propertyId, input));

    [Authorize(Roles = Access.Management), HttpGet("reports")] public IActionResult Reports() => Ok(OperationsReports.Catalog);
    [Authorize(Roles = Access.Management), HttpGet("reports/{key}")]
    public async Task<IActionResult> Report(string key, [FromQuery] ListQuery query, CancellationToken cancellationToken)
    {
        var data = await reports.Build(key, query, cancellationToken);
        if (query.Format is { Length: > 0 } format) return Tabular.File(Response, data, format, $"NestStay-{key}-{Clock.Today:yyyy-MM-dd}");
        var (page, size) = (Math.Max(1, query.Page ?? 1), Math.Clamp(query.PageSize ?? 25, 1, 100));
        return Ok(new { data.Title, data.Subtitle, data.Columns, rows = data.Rows.Skip((page - 1) * size).Take(size), data.Totals, page, pageSize = size, total = data.Rows.Count });
    }
}

[ApiController, Route("api/stock"), Authorize(Roles = Teams.Stock)]
public sealed class StockController(StockService stock) : ControllerBase
{
    [HttpGet] public Task<IActionResult> List([FromQuery] ListQuery query, string? category, CancellationToken cancellationToken) => stock.Rows(query, category).ToResult(query, "stock", cancellationToken);
    [HttpGet("movements")] public Task<IActionResult> Movements([FromQuery] ListQuery query, int? itemId, string? kind, CancellationToken cancellationToken) => stock.Movements(query, itemId, kind).ToResult(query, "stock-movements", cancellationToken);
    [HttpPost, Transactional("Create", "stock")] public async Task<IActionResult> Create(StockItemRequest input) => StatusCode(StatusCodes.Status201Created, await stock.Save(input, null));
    [HttpPut("{id:int}"), Transactional("Edit", "stock")] public async Task<IActionResult> Update(int id, StockItemRequest input) => Ok(await stock.Save(input, id));
    [HttpPost("purchases"), Transactional("Buy", "stock")] public async Task<IActionResult> Buy(StockPurchase input) => Ok(await stock.Buy(input, IdempotencyKey.From(Request)));
    [HttpPost("use/{propertyId:int}"), Transactional("Use", "stock")] public async Task<IActionResult> Use(int propertyId, StockUse input) => Ok(await stock.UseHere(propertyId, input, IdempotencyKey.From(Request)));
    [HttpPost("losses"), Transactional("Write off", "stock")] public async Task<IActionResult> Lose(StockLoss input) => Ok(await stock.WriteOff(input));
    [Authorize(Roles = Access.Management), HttpPost("counts"), Transactional("Correct", "stock")] public async Task<IActionResult> Count(StockCount input) => Ok(await stock.Count(input));
    [Authorize(Roles = Access.Management), HttpPost("transfers"), Transactional("Transfer", "stock")] public async Task<IActionResult> Transfer(StockTransfer input) => Ok(await stock.Transfer(input, IdempotencyKey.From(Request)));
    [Authorize(Roles = Access.Management), HttpPost("{id:int}/archive"), Transactional("Archive", "stock")] public async Task<IActionResult> Archive(int id) { await stock.Archive(id); return NoContent(); }
}

// The names alone, for everybody who records what they used.
[ApiController, Route("api/stock/items"), Authorize(Roles = Access.Staff)]
public sealed class StockNamesController(StockService stock) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Items(int? propertyId) => Ok(await stock.Names(propertyId));
}

[ApiController, Route("api/assets"), Authorize(Roles = Teams.Assets)]
public sealed class AssetsController(AssetService assets, FinanceFiles files) : FilesController(files)
{
    [HttpGet] public Task<IActionResult> List([FromQuery] ListQuery query, string? category, int? roomId, CancellationToken cancellationToken) => assets.Rows(query, category, roomId).ToResult(query, "assets", cancellationToken);
    [HttpGet("{id:int}")] public async Task<IActionResult> Get(int id) => Ok(await assets.Get(id));
    [HttpGet("find")] public async Task<IActionResult> Find([FromQuery] string? code) => Ok(await assets.ByCode(code ?? ""));
    [Authorize(Roles = Access.Management), HttpPost, Transactional("Create", "assets")] public async Task<IActionResult> Create(AssetRequest input) => StatusCode(StatusCodes.Status201Created, await assets.Save(input, null));
    [Authorize(Roles = Access.Management), HttpPut("{id:int}"), Transactional("Edit", "assets")] public async Task<IActionResult> Update(int id, AssetRequest input) => Ok(await assets.Save(input, id));
    [Authorize(Roles = Access.Management), HttpPost("{id:int}/move"), Transactional("Move", "assets")] public async Task<IActionResult> Move(int id, AssetMove input) { await assets.Move(id, input); return NoContent(); }
    [HttpPost("{id:int}/reports"), Transactional("Report", "assets")] public async Task<IActionResult> Report(int id, AssetReport input) => Ok(await assets.Report(id, input, IdempotencyKey.From(Request)));
    [Authorize(Roles = Access.Management), HttpPost("{id:int}/retire"), Transactional("Retire", "assets")] public async Task<IActionResult> Retire(int id, Reason input) { await assets.Retire(id, input.Text); return NoContent(); }
    [HttpPost("{id:int}/photos"), Transactional("Add photo", "assets"), RequestSizeLimit(Teams.Upload)] public Task<IActionResult> AddPhoto(int id, IFormFile? file, CancellationToken cancellationToken) => Keep(FinanceFiles.Asset, id, file, null, cancellationToken);
    [HttpGet("{id:int}/photos/{fileId:int}")] public Task<IActionResult> Photo(int id, int fileId, CancellationToken cancellationToken) => Show(FinanceFiles.Asset, id, fileId, cancellationToken);
}
public sealed record Reason([Required, MaxLength(500)] string Text);

[ApiController, Route("api/inspections"), Authorize(Roles = Teams.Assets)]
public sealed class InspectionsController(AssetService assets, FinanceFiles files) : FilesController(files)
{
    readonly FinanceFiles kept = files;
    [HttpGet] public async Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => Ok(await assets.Inspections(query, cancellationToken));
    [HttpGet("rooms")] public async Task<IActionResult> Rooms(int propertyId) => Ok(await assets.Rooms(propertyId));
    [HttpPost, Transactional("Create", "inspections")] public async Task<IActionResult> Create(InspectionRequest input) => StatusCode(StatusCodes.Status201Created, await assets.Inspect(input));
    [Authorize(Roles = Access.Management), HttpPost("{id:int}/decision"), Transactional("Decide", "inspections")] public async Task<IActionResult> Decide(int id, Decision input) { await assets.Decide(id, input.Approve); return NoContent(); }
    [HttpGet("{id:int}/photos")] public async Task<IActionResult> Photos(int id, CancellationToken cancellationToken) => Ok(await kept.List(FinanceFiles.Inspection, id, cancellationToken));
    [HttpPost("{id:int}/photos"), Transactional("Add photo", "inspections"), RequestSizeLimit(Teams.Upload)] public Task<IActionResult> AddPhoto(int id, IFormFile? file, CancellationToken cancellationToken) => Keep(FinanceFiles.Inspection, id, file, null, cancellationToken);
    [HttpGet("{id:int}/photos/{fileId:int}")] public Task<IActionResult> Photo(int id, int fileId, CancellationToken cancellationToken) => Show(FinanceFiles.Inspection, id, fileId, cancellationToken);
}

[ApiController, Route("api"), Authorize(Roles = Access.Management)]
public sealed class VendorsController(VendorService vendors, FinanceFiles files) : FilesController(files)
{
    readonly FinanceFiles kept = files;
    [HttpGet("vendors")] public async Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => Ok(await vendors.List(query, cancellationToken));
    [HttpGet("vendors/names")] public async Task<IActionResult> Names(int? propertyId) => Ok(await vendors.Names(propertyId));
    [HttpGet("vendors/{id:int}")] public async Task<IActionResult> Get(int id) => Ok(await vendors.Get(id));
    [HttpPost("vendors"), Transactional("Create", "vendors")] public async Task<IActionResult> Create(VendorRequest input) => StatusCode(StatusCodes.Status201Created, await vendors.Save(input, null));
    [HttpPut("vendors/{id:int}"), Transactional("Edit", "vendors")] public async Task<IActionResult> Update(int id, VendorRequest input) => Ok(await vendors.Save(input, id));

    [HttpGet("work-orders")] public async Task<IActionResult> Orders([FromQuery] ListQuery query, int? vendorId, CancellationToken cancellationToken) => query.Format is { Length: > 0 } ? await vendors.Orders(query, vendorId).ToResult(query, "work-orders", cancellationToken) : Ok(await vendors.OrderPage(query, vendorId, cancellationToken));
    [HttpPost("work-orders"), Transactional("Create", "work orders")] public async Task<IActionResult> Issue(WorkOrderRequest input) => StatusCode(StatusCodes.Status201Created, await vendors.Issue(input));
    [HttpPost("work-orders/{id:int}/status"), Transactional("Status", "work orders")] public async Task<IActionResult> Progress(int id, WorkOrderProgress input) => Ok(await vendors.Progress(id, input));
    [HttpPost("work-orders/{id:int}/rating"), Transactional("Rate", "work orders")] public async Task<IActionResult> Rate(int id, ServiceRating input) { await vendors.Rate(id, input); return NoContent(); }

    [HttpGet("vendor-bills")] public async Task<IActionResult> Bills([FromQuery] ListQuery query, int? vendorId, CancellationToken cancellationToken) => query.Format is { Length: > 0 } ? await vendors.Bills(query, vendorId).ToResult(query, "vendor-bills", cancellationToken) : Ok(await vendors.BillPage(query, vendorId, cancellationToken));
    [HttpPost("vendor-bills"), Transactional("Create", "vendor bills")] public async Task<IActionResult> Bill(VendorBillRequest input) => StatusCode(StatusCodes.Status201Created, await vendors.Bill(input));
    // Spending the owner's money on a bill is the owner's decision, like an expense above the limit.
    [Authorize(Roles = Access.Owners), HttpPost("vendor-bills/{id:int}/decision"), Transactional("Decide", "vendor bills")] public async Task<IActionResult> Decide(int id, Decision input) { await vendors.Decide(id, input.Approve); return NoContent(); }
    [HttpPost("vendor-bills/{id:int}/payments"), Transactional("Pay", "vendor bills")] public async Task<IActionResult> Pay(int id, VendorPaymentRequest input) => Ok(await vendors.Pay(id, input, IdempotencyKey.From(Request)));
    [HttpGet("vendor-bills/{id:int}/files")] public async Task<IActionResult> BillFiles(int id, CancellationToken cancellationToken) => Ok(await kept.List(FinanceFiles.Bill, id, cancellationToken));
    [HttpPost("vendor-bills/{id:int}/files"), Transactional("Add file", "vendor bills"), RequestSizeLimit(Teams.Upload)] public Task<IActionResult> AddFile(int id, IFormFile? file, CancellationToken cancellationToken) => Keep(FinanceFiles.Bill, id, file, null, cancellationToken);
    [HttpGet("vendor-bills/{id:int}/files/{fileId:int}")] public Task<IActionResult> BillFile(int id, int fileId, CancellationToken cancellationToken) => Show(FinanceFiles.Bill, id, fileId, cancellationToken);
}

[ApiController, Route("api/food"), Authorize(Roles = Teams.Kitchen)]
public sealed class FoodController(FoodService food) : ControllerBase
{
    [HttpGet("day")] public async Task<IActionResult> Day(int propertyId, DateOnly? date) => Ok(await food.Day(propertyId, date ?? Clock.Today));
    [HttpGet("attendance")] public async Task<IActionResult> Attendance(int propertyId, DateOnly? date, string? meal) => Ok(await food.Attendance(propertyId, date ?? Clock.Today, meal ?? "breakfast"));
    [HttpPost("cooked"), Transactional("Record cooking", "meals")] public async Task<IActionResult> Cook(MealCooked input) => Ok(await food.Cook(input));
    [HttpPost("waste"), Transactional("Record waste", "meals")] public async Task<IActionResult> Waste(MealWaste input) { await food.Waste(input); return NoContent(); }
    [HttpPost("scan"), Transactional("Scan pass", "meals")] public async Task<IActionResult> Scan(MealScan input) => Ok(await food.Scan(input));
    [HttpPost("serve/{propertyId:int}"), Transactional("Serve", "meals")] public async Task<IActionResult> Serve(int propertyId, MealServed input) => Ok(await food.Serve(propertyId, input));
    [HttpGet("recipes")] public async Task<IActionResult> Recipes() => Ok(await food.Recipes());
    [HttpPost("recipes"), Transactional("Create", "recipes")] public async Task<IActionResult> AddRecipe(RecipeRequest input) => StatusCode(StatusCodes.Status201Created, await food.SaveRecipe(input, null));
    [HttpPut("recipes/{id:int}"), Transactional("Edit", "recipes")] public async Task<IActionResult> EditRecipe(int id, RecipeRequest input) => Ok(await food.SaveRecipe(input, id));
    [HttpDelete("recipes/{id:int}"), Transactional("Delete", "recipes")] public async Task<IActionResult> DeleteRecipe(int id) { await food.DeleteRecipe(id); return NoContent(); }
    [HttpGet("plans")] public async Task<IActionResult> Plans(int? propertyId) => Ok(await food.Plans(propertyId));
    [Authorize(Roles = Access.Management), HttpPost("plans"), Transactional("Create", "meal plans")] public async Task<IActionResult> AddPlan(MealPlanRequest input) => StatusCode(StatusCodes.Status201Created, await food.SavePlan(input, null));
    [Authorize(Roles = Access.Management), HttpPut("plans/{id:int}"), Transactional("Edit", "meal plans")] public async Task<IActionResult> EditPlan(int id, MealPlanRequest input) => Ok(await food.SavePlan(input, id));
    [HttpGet("plans/{id:int}/residents")] public async Task<IActionResult> Members(int id) => Ok(await food.Subscriptions(id));
    [Authorize(Roles = Access.Management), HttpPost("plans/{id:int}/residents"), Transactional("Add resident", "meal plans")] public async Task<IActionResult> Join(int id, MealSubscribe input) => StatusCode(StatusCodes.Status201Created, await food.Subscribe(id, input));
    [Authorize(Roles = Access.Management), HttpPost("subscriptions/{id:int}/end"), Transactional("End", "meal plans")] public async Task<IActionResult> Leave(int id) { await food.Unsubscribe(id); return NoContent(); }
}

[ApiController, Route("api/laundry/{id:int}"), Authorize(Roles = Teams.Laundry)]
public sealed class LaundryController(LaundryService laundry) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Get(int id) => Ok(await laundry.Get(id));
    [HttpPut("items"), Transactional("Count", "laundry")] public async Task<IActionResult> Count(int id, LaundryCount input) => Ok(await laundry.Count(id, input));
    [HttpPost("problem"), Transactional("Report problem", "laundry")] public async Task<IActionResult> Problem(int id, LaundryProblem input) { await laundry.Problem(id, input, null); return NoContent(); }
    [HttpPost("answer"), Transactional("Answer problem", "laundry")] public async Task<IActionResult> Answer(int id, Reason input) { await laundry.Answer(id, input.Text); return NoContent(); }
}

[ApiController, Route("api/gate"), Authorize(Roles = Teams.Gate)]
public sealed class GateController(GateService gate) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Register([FromQuery] ListQuery query, string? view, CancellationToken cancellationToken) => Ok(await gate.Register(query, view, cancellationToken));
    [HttpGet("hosts")] public async Task<IActionResult> Hosts(int propertyId) => Ok(await gate.Hosts(propertyId));
    [HttpGet("pass")] public async Task<IActionResult> Look([FromQuery] string? code) => Ok(await gate.Look(code ?? ""));
}

[ApiController, Route("api/team"), Authorize(Roles = Access.Management)]
public sealed class TeamController(TeamService team) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => Ok(await team.List(query, cancellationToken));
    [HttpGet("accounts")] public async Task<IActionResult> Accounts(int? propertyId) => Ok(await team.Accounts(propertyId));
    [HttpPost, Transactional("Create", "staff")] public async Task<IActionResult> Create(StaffRequest input) => StatusCode(StatusCodes.Status201Created, await team.Save(input, null));
    [HttpPut("{id:int}"), Transactional("Edit", "staff")] public async Task<IActionResult> Update(int id, StaffRequest input) => Ok(await team.Save(input, id));
    [HttpGet("shifts")] public async Task<IActionResult> Shifts() => Ok(await team.Shifts());
    [HttpPost("shifts"), Transactional("Create", "shifts")] public async Task<IActionResult> AddShift(ShiftRequest input) => StatusCode(StatusCodes.Status201Created, await team.SaveShift(input, null));
    [HttpPut("shifts/{id:int}"), Transactional("Edit", "shifts")] public async Task<IActionResult> EditShift(int id, ShiftRequest input) => Ok(await team.SaveShift(input, id));
    [HttpGet("attendance")] public async Task<IActionResult> Attendance(int? propertyId, DateOnly? date) => Ok(await team.Sheet(propertyId, date ?? Clock.Today));
    [HttpPut("attendance"), Transactional("Mark attendance", "staff")] public async Task<IActionResult> Mark(AttendanceRequest input) { await team.Mark(input); return NoContent(); }
    [HttpGet("leave")] public async Task<IActionResult> Leave([FromQuery] ListQuery query, CancellationToken cancellationToken) => Ok(await team.Leaves(query, cancellationToken));
    [HttpPost("leave/{id:int}/decision"), Transactional("Decide leave", "staff")] public async Task<IActionResult> Decide(int id, Decision input) { await team.DecideLeave(id, input); return NoContent(); }
    [HttpGet("salaries")] public async Task<IActionResult> Salaries(string? month, int? propertyId) => Ok(await team.Salaries(month ?? Clock.Today.ToString("yyyy-MM"), propertyId));
    [HttpGet("{id:int}/salaries")] public async Task<IActionResult> History(int id) => Ok(await team.History(id));
    [HttpPost("{id:int}/salaries"), Transactional("Pay salary", "staff")] public async Task<IActionResult> Pay(int id, SalaryRequest input) => Ok(await team.Pay(id, input));
}

// What the signed-in staff member does for themselves.
[ApiController, Route("api/my-work"), Authorize(Roles = Access.Staff)]
public sealed class MyWorkController(TeamService team) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> Mine() => Ok(await team.Mine());
    [HttpPost("check-in"), Transactional("Check in", "staff")] public async Task<IActionResult> CheckIn() => Ok(await team.CheckInOut(false));
    [HttpPost("check-out"), Transactional("Check out", "staff")] public async Task<IActionResult> CheckOut() => Ok(await team.CheckInOut(true));
    [HttpPost("leave"), Transactional("Ask for leave", "staff")] public async Task<IActionResult> Leave(LeaveRequest input) => StatusCode(StatusCodes.Status201Created, await team.AskLeave(input));
    [HttpPost("leave/{id:int}/cancel"), Transactional("Cancel leave", "staff")] public async Task<IActionResult> Cancel(int id) { await team.CancelLeave(id); return NoContent(); }
}

[ApiController, Route("api/notifications/mine"), Authorize, Saas.OpenWhenExpired]
public sealed class MyNoticesController(MyNotices notices) : ControllerBase
{
    [HttpGet] public async Task<IActionResult> List([FromQuery] ListQuery query, CancellationToken cancellationToken) => Ok(await notices.List(query, cancellationToken));
    [HttpPost("read")] public async Task<IActionResult> Read() { await notices.Read(); return NoContent(); }
}
