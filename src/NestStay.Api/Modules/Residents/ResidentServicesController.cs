using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;
using NestStay.Api.Modules.Operations;

namespace NestStay.Api.Modules.Residents;

// What a resident does about their own requests. Every call is limited to the signed-in resident's own records.
[ApiController, Route("api/resident"), Authorize(Roles = Access.Resident)]
public sealed class ResidentServicesController(PortalService portal, MaintenanceService maintenance, WorkService work, LaundryService laundry, GateService gate, FoodService food) : ControllerBase
{
    async Task<int> Me() => (await portal.Current()).Id;

    [HttpGet("services")] public async Task<IActionResult> Services() => Ok(await portal.Services());
    [HttpGet("complaints/{id:int}")] public async Task<IActionResult> Complaint(int id) => Ok(await maintenance.ForResident(id, await Me()));
    [HttpPost("complaints/{id:int}/confirm"), Transactional("Confirm", "complaints")] public async Task<IActionResult> Confirm(int id, ServiceRating input) { await maintenance.Confirm(id, await Me(), input); return NoContent(); }
    [HttpPost("complaints/{id:int}/reopen"), Transactional("Reopen", "complaints")] public async Task<IActionResult> Reopen(int id, Reason input) { await maintenance.Reopen(id, await Me(), input.Text); return NoContent(); }
    [HttpPost("services/{id:int}/rating"), Transactional("Rate", "tasks")] public async Task<IActionResult> Rate(int id, ServiceRating input) { await work.Rate(id, await Me(), input); return NoContent(); }

    [HttpPost("laundry"), Transactional("Create", "laundry")] public async Task<IActionResult> Laundry(LaundryRequest input) => StatusCode(StatusCodes.Status201Created, await portal.Laundry(input));
    [HttpGet("laundry/{id:int}")] public async Task<IActionResult> LaundryStatus(int id) => Ok(await laundry.Get(id, await Me()));
    [HttpPost("laundry/{id:int}/problem"), Transactional("Report problem", "laundry")] public async Task<IActionResult> Problem(int id, LaundryProblem input) { await laundry.Problem(id, input, await Me()); return NoContent(); }

    [HttpGet("visitors/{id:int}")] public async Task<IActionResult> Visit(int id) => Ok(await gate.ForResident(id, await Me()));
    [HttpPost("visitors/{id:int}/answer"), Transactional("Answer", "visitors")] public async Task<IActionResult> Answer(int id, VisitAnswer input) { await gate.Answer(id, await Me(), input.Approve); return NoContent(); }

    [HttpGet("meals")] public async Task<IActionResult> Meals() => Ok(await food.Week(await portal.Current()));
    [HttpPost("meals"), Transactional("Answer", "meals")] public async Task<IActionResult> Choose(MealAnswer input) => Ok(await food.Choose(await portal.Current(), input));
    [HttpGet("meals/pass")] public async Task<IActionResult> Pass() => Ok(food.Pass(await Me()));
}
public sealed record VisitAnswer(bool Approve);
