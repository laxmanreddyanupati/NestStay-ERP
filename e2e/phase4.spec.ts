import { expect, test, type APIRequestContext, type Browser, type Page } from "@playwright/test";
import { as, mail, shot, signIn, today, ui, unique, workspace } from "./controls";

test.use({ actionTimeout: 12_000 });
const toast = (page: Page, text: string | RegExp) => expect(page.locator(".toasts").getByText(text).last()).toBeVisible();
const stat = (page: Page, name: string) => page.locator("#content .stat").filter({ hasText: name }).first();
const PASSWORD = "ChangedPerson@123", photo = "public/stay/room.jpg";

// One property with one room. Staff and residents get a login they have already changed.
async function house(request: APIRequestContext) {
  const owner = await workspace(request), { call } = owner;
  const property = await call("POST", "properties", { name: "Palm Court", location: "Madhapur", gender: "Co-living" });
  const room = await call("POST", "rooms", { propertyId: property.id, number: "101", floor: 1, capacity: 3, rent: 6000, isAc: false, amenities: "" });
  const ready = async (email: string, temporary: string) => { await (await as(request, email, temporary))("POST", "auth/change-password", { currentPassword: temporary, newPassword: PASSWORD }); return { email, call: await as(request, email, PASSWORD) }; };
  const live = async (name: string, bed: number) => {
    const email = `${unique()}@example.test`, made = await call("POST", "residents", { name, phone: `91234567${10 + bed}`, email, roomId: room.id, bed, joinedOn: today(-20), deposit: 10000, portalEnabled: true });
    return { ...made, ...(await ready(email, (await mail(request, email)).at(-1)!.text.match(/Temporary password: (\S+)/)![1])) };
  };
  const hire = async (name: string, role: string, more: object = {}) => {
    const email = `${unique()}@example.test`, login = await call("POST", "staff-access", { name, email, temporaryPassword: "Temporary@123", role });
    await call("PUT", `staff-access/${login.id}/properties`, [property.id]);
    const person = await call("POST", "team", { propertyId: property.id, name, designation: role, phone: "9000000001", salary: 15000, userId: login.id, ...more });
    return { userId: login.id as number, staffId: person.id as number, ...(await ready(email, "Temporary@123")) };
  };
  return { owner, call, property, room, live, hire };
}
async function open(browser: Browser, baseURL: string | undefined, email: string, resident = false, phone = false) {
  const page = await (await browser.newContext({ baseURL, ...(phone ? { viewport: { width: 390, height: 844 } } : {}) })).newPage();
  page.setDefaultTimeout(12_000);
  await signIn(page, email, PASSWORD, resident);
  return page;
}
const visit = (page: Page, name: string) => page.getByLabel("Resident navigation").selectOption(name);

test("A complaint goes from the resident to the right person and back", async ({ page, request, browser, baseURL }) => {
  test.setTimeout(120_000);
  const { owner, live, hire, call, property } = await house(request);
  await call("PUT", "automations/maintenance-assignment", { enabled: true, email: false });
  const asha = await live("Asha Rao", 1), mohan = await hire("Mohan Das", "MaintenanceStaff", { skills: ["Plumbing"] });
  await hire("Ravi Singh", "MaintenanceStaff", { skills: ["Electrical"] });

  const resident = await open(browser, baseURL, asha.email, true), r = ui(resident);
  await visit(resident, "Complaints");
  const form = resident.locator(".rs-form");
  await form.getByRole("button", { name: "Plumbing" }).click();
  await form.getByLabel("Kind of problem").selectOption("Leak");
  await form.getByLabel("Issue").fill("Tap is leaking");
  await form.getByLabel("Details").fill("Under the basin.");
  await form.getByLabel("Priority").selectOption("High");
  await form.getByLabel("Photo").setInputFiles(photo);
  await r.button("Submit request").click();
  await toast(resident, "Request submitted");
  await expect(resident.locator(".requests")).toContainText("with Mohan Das");

  const staff = await open(browser, baseURL, mohan.email, false, true), s = ui(staff), dialog = staff.locator("#editor");
  await expect(staff.getByRole("button", { name: /^Notifications, [1-9]/ })).toBeVisible();
  await staff.getByRole("row", { name: /Tap is leaking/ }).getByRole("button", { name: "Open" }).click();
  await expect(dialog.getByText("Plumbing, Leak")).toBeVisible();
  await staff.screenshot({ path: shot("phase4-staff-ticket"), fullPage: true });
  const move = async (status: string, note: string) => { await s.input("status").selectOption(status); await s.input("stepNote").fill(note); await s.button("Update status").click(); await toast(staff, "Status updated"); await expect(dialog.locator(".details")).toContainText(status); };
  await move("In progress", "On my way");
  await dialog.getByLabel("Taken").selectOption("After");
  await dialog.locator("input[type=file]").setInputFiles(photo);
  await s.button("Add photo").click();
  await expect(dialog.getByText("After", { exact: true })).toBeVisible();
  await dialog.getByLabel("Note", { exact: true }).fill("The washer was old");
  await s.button("Add note").click();
  await expect(dialog.getByText("The washer was old")).toBeVisible();
  await s.button("Add cost").click();
  await dialog.getByLabel("What it was for").fill("New washer");
  await dialog.getByLabel("Amount (₹)").fill("120");
  await s.button("Save cost").click();
  // Staff outside finance can ask, and the owner decides.
  await toast(staff, "Cost sent to the owner for approval");
  await move("Resolved", "Changed the washer");

  await resident.reload();
  await expect(resident.getByText("Waiting for your answer")).toBeVisible();
  await r.button("Answer Tap is leaking").click();
  // The resident sees what was done, but not the note for staff.
  await r.button("See progress of Tap is leaking").click();
  await expect(resident.getByRole("dialog")).toContainText("Changed the washer");
  await expect(resident.getByRole("dialog")).not.toContainText("The washer was old");
  await r.button("Close").click();
  await r.button("No, look again").click();
  await resident.getByLabel("Tell us what is not fixed").fill("It drips again");
  await r.button("Send").click();
  await toast(resident, "We will look at it again");
  await mohan.call("PATCH", `records/complaints/${(await asha.call("GET", "resident/dashboard")).complaints[0].id}`, { status: "Resolved", note: "Changed the tap" });
  await resident.reload();
  await r.button("Answer Tap is leaking").click();
  await r.button("Yes, it is fixed").click();
  await resident.getByLabel("Stars").selectOption("4");
  await r.button("Confirm and close").click();
  await toast(resident, "Thank you. The request is closed.");

  // Others on the board: one on its way to Ravi, one that nobody is asked to fix.
  const other = (subject: string, category: string, priority: string) => call("POST", "records/complaints", { propertyId: property.id, data: { subject, category, priority, details: "Seen on the morning round." } });
  await other("Corridor light is out", "Electrical", "High");
  await other("Gate lock is stiff", "Other", "Low");
  await signIn(page, owner.email);
  const o = ui(page);
  await o.open("Maintenance");
  await o.button("Board").click();
  await expect(page.getByRole("region", { name: "Closed" })).toContainText("Tap is leaking");
  await expect(page.getByRole("region", { name: "Assigned" })).toContainText("Corridor light is out");
  await page.screenshot({ path: shot("phase4-board"), fullPage: true });
  await page.getByRole("region", { name: "Closed" }).getByRole("button", { name: /Open|Tap is leaking/ }).first().click();
  await expect(page.locator("#editor")).toContainText("4 of 5");
  await page.keyboard.press("Escape");
  await o.open("Expenses");
  await expect(page.getByRole("row", { name: /New washer/ })).toContainText("₹120");
  await expect(page.getByRole("row", { name: /New washer/ })).toContainText("Awaiting approval");
});

test("Equipment is registered, serviced on a schedule, moved and looked up by its label", async ({ page, request, browser, baseURL }) => {
  test.setTimeout(120_000);
  const { owner, hire, call } = await house(request), mohan = await hire("Mohan Das", "MaintenanceStaff");
  await call("POST", "rooms", { propertyId: (await call("GET", "properties"))[0].id, number: "102", floor: 1, capacity: 1, rent: 6000, isAc: false, amenities: "" });
  const { open: go, button, input, act } = ui(page), dialog = page.locator("#editor");
  await signIn(page, owner.email);
  await go("Assets");
  await button("Add new").click();
  await input("name").fill("Split AC");
  await input("category").selectOption("Air conditioner");
  await input("roomId").selectOption({ label: "101" });
  await input("cost").fill("32000");
  await input("amcUntil").fill(today(10));
  await button("Save").click();
  await expect(dialog.getByAltText("Label AC-0001")).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(page.locator(".asset")).toContainText("AC-0001");

  await go("Servicing");
  await button("Schedules").click();
  await button("New schedule").click();
  await input("title").fill("Clean the filters");
  await input("category").selectOption("Air conditioner");
  await input("assetId").selectOption({ label: "AC-0001 Split AC" });
  await input("assigneeUserId").selectOption({ index: 1 });
  await input("dueOn").fill(today());
  await input("checklist").fill("Switch off the power\nWash the filters");
  await input("photo").check();
  await button("Save").click();
  await toast(page, "Schedule saved");
  await button("Create due tasks now").click();
  await toast(page, "1 task created");
  await button("Create due tasks now").click();
  await toast(page, "Nothing is due now");
  await button("Calendar").click();
  await expect(page.getByRole("button", { name: /0 of 1 done/ })).toBeVisible();
  await page.screenshot({ path: shot("phase4-calendar"), fullPage: true });

  // The person doing it cannot finish without the steps and the photo.
  const staff = await open(browser, baseURL, mohan.email), s = ui(staff), task = staff.locator("#editor");
  await staff.getByRole("row", { name: /Clean the filters/ }).getByRole("button", { name: "Open" }).click();
  await s.button("Start").click();
  await toast(staff, "Task updated");
  await s.button("Finish").click();
  await expect(task.getByRole("alert")).toBeVisible();
  for (const step of ["Switch off the power", "Wash the filters"]) await task.getByLabel(step).check();
  await expect(task.getByText("Checklist, 2 of 2 done")).toBeVisible();
  await task.locator("input[type=file]").setInputFiles(photo);
  await s.button("Add photo").click();
  await expect(task.getByText("After", { exact: true })).toBeVisible();
  await s.button("Finish").click();
  await toast(staff, "Task updated");
  await expect(task.getByText("Finished", { exact: true })).toBeVisible();

  await go("Assets");
  await button("Find by label").click();
  await page.getByLabel("Asset code").fill("ac-0001");
  await button("Find").click();
  await expect(dialog).toContainText("Clean the filters");
  await button("Move").click();
  await input("roomId").selectOption({ label: "102" });
  await dialog.getByRole("button", { name: "Move", exact: true }).click();
  await toast(page, "Asset moved");
  await expect(dialog.locator(".timeline")).toContainText("102");
  await page.screenshot({ path: shot("phase4-asset") });
  await page.keyboard.press("Escape");
  await expect(dialog).toHaveCount(0);
  void act;
});

test("Residents answer for meals, and the kitchen cooks, serves and records waste", async ({ page, request, browser, baseURL }) => {
  test.setTimeout(120_000);
  const { owner, live, hire, call, property } = await house(request);
  const asha = await live("Asha Rao", 1), bela = await live("Bela Sen", 2), cook = await hire("Kiran Cook", "KitchenManager");
  const rules = await call("GET", `operations/rules/${property.id}`);
  for (const meal of Object.values(rules.meals.deadlines) as { daysBefore: number; time: string }[]) { meal.daysBefore = 0; meal.time = "23:59"; }
  await call("PUT", `operations/rules/${property.id}`, { visits: rules.visits, meals: { ...rules.meals, guestPrice: 80 }, laundry: rules.laundry });
  const weekday = new Date(today() + "T12:00:00Z").toLocaleDateString("en-US", { weekday: "long", timeZone: "UTC" });
  const menu = await call("POST", "records/menu", { propertyId: property.id, data: { day: weekday, breakfast: "Idli", lunch: "Rice, Dal", dinner: "Chapati", dinnerNonVeg: "Chicken curry" } });
  await call("PATCH", `records/menu/${menu.id}`, { status: "Published" });
  await call("POST", "stock", { propertyId: property.id, name: "Rice grain", category: "Food", unit: "kg", minimum: 2, opening: 10, openingCost: 500 });

  const resident = await open(browser, baseURL, asha.email, true, true), r = ui(resident);
  await visit(resident, "Weekly Food Menu");
  const lunch = resident.locator(".meal-day").first().locator("li").filter({ hasText: "Rice, Dal" });
  await lunch.getByRole("button", { name: /^Guests/ }).click();
  await resident.getByLabel("Guests eating with you").fill("1");
  await r.button("Save").click();
  await expect(lunch).toContainText("1 guest");
  await expect(lunch.getByRole("button", { name: /^Eating lunch/ })).toHaveAttribute("aria-pressed", "true");
  await resident.screenshot({ path: shot("phase4-resident-meals"), fullPage: true });
  await bela.call("POST", "resident/meals", { date: today(), meal: "lunch", answer: "Out" });

  const kitchen = await open(browser, baseURL, cook.email), k = ui(kitchen), dialog = kitchen.locator("#editor");
  await k.open("Kitchen");
  await expect(kitchen.getByText("Estimated counts are for planning.", { exact: false })).toBeVisible();
  const card = kitchen.getByRole("region", { name: "Lunch", exact: true });
  await expect(card.locator(".stat").filter({ hasText: "Opted out" })).toContainText("1");
  await expect(card.locator(".stat").filter({ hasText: "Estimated meals" })).toContainText("2");
  await expect(card).toContainText("No recipe yet: Rice, Dal.");
  await k.button("Recipes").click();
  await k.button("New recipe").click();
  await k.input("dish").fill("Rice");
  await k.input("servings").fill("10");
  await dialog.getByLabel("Ingredients, item 1").selectOption({ label: "Rice grain (kg)" });
  await dialog.getByLabel("Quantity in kg").fill("1.5");
  await k.button("Save").click();
  await toast(kitchen, "Recipe saved");
  await k.button("To prepare").click();
  await expect(card).toContainText("0.3 kg");
  await kitchen.screenshot({ path: shot("phase4-kitchen"), fullPage: true });
  await card.getByRole("button", { name: "Record cooking" }).click();
  await k.button("Save").click();
  await toast(kitchen, "Cooking recorded");
  await expect(card).toContainText("₹15");
  await card.getByRole("button", { name: "Record waste" }).click();
  await k.input("kilograms").fill("0.5");
  await k.button("Save").click();
  await toast(kitchen, "Waste recorded");

  await k.button("Serving").click();
  await kitchen.getByLabel("Meal", { exact: true }).selectOption("lunch");
  const { code } = await asha.call("GET", "resident/meals/pass");
  await kitchen.getByLabel("Meal code").fill(code);
  await k.button("Mark as served").click();
  await expect(kitchen.getByText("Served: Asha Rao", { exact: false })).toBeVisible();
  await kitchen.getByLabel("Meal code").fill(code);
  await k.button("Mark as served").click();
  await expect(kitchen.getByRole("alert")).toContainText("already served");

  await signIn(page, owner.email);
  const o = ui(page);
  await o.open("Inventory");
  await expect(page.getByRole("row", { name: /Rice grain/ })).toContainText("9.7 kg");
});

test("Laundry is counted, washed, returned and charged on the next invoice", async ({ page, request, browser, baseURL }) => {
  test.setTimeout(120_000);
  const { owner, live, hire, call, property } = await house(request), asha = await live("Asha Rao", 1);
  await hire("Hema Clean", "HousekeepingStaff");
  const { open: go, button, input, act } = ui(page), dialog = page.locator("#editor");
  await signIn(page, owner.email);
  await go("Laundry");
  await button("Laundry rules").click();
  if (await page.getByLabel("Charge for laundry").count() === 0) await input("propertyId").selectOption(String(property.id));
  await page.getByLabel("Charge for laundry").check();
  await input("freePieces").fill("2");
  await input("piecePrice").fill("10");
  await button("Save rules").click();
  await toast(page, "Rules saved");

  const resident = await open(browser, baseURL, asha.email, true), r = ui(resident);
  await visit(resident, "Laundry Requests");
  const form = resident.locator(".rs-form");
  await form.getByLabel(/^Shirts/).fill("5");
  await form.getByLabel("Pickup date").fill(today());
  await r.button("Submit request").click();
  await toast(resident, "Request submitted");
  await expect(resident.locator(".requests")).toContainText("5 pieces");

  await page.reload();
  await go("Laundry");
  await act("Laundry", "Details");
  for (const step of ["Accept", "Mark as picked up"]) { await button(step).click(); await toast(page, "Task updated"); }
  await expect(dialog.getByText("Picked up", { exact: true }).first()).toBeVisible();
  for (const step of ["Mark as washing", "Mark as ready", "Mark as delivered"]) await button(step).click();
  await expect(dialog.getByText("Delivered", { exact: true }).first()).toBeVisible();
  await expect(dialog).toContainText("₹30, on the next invoice");
  await page.screenshot({ path: shot("phase4-laundry"), fullPage: true });

  await resident.reload();
  await visit(resident, "Laundry Requests");
  await resident.getByRole("button", { name: /^Rate this/ }).click();
  await r.button("Send rating").click();
  await expect(resident.getByText("You gave 5 of 5 stars.")).toBeVisible();
  await resident.getByRole("button", { name: /^See clothes in/ }).click();
  await r.button("Something is missing or damaged").click();
  await resident.getByLabel("Describe them").fill("One blue shirt");
  await r.button("Report").click();
  await toast(resident, "Problem reported");
});

test("A visitor pass is approved, checked at the gate and works once", async ({ page, request, browser, baseURL }) => {
  test.setTimeout(120_000);
  const { owner, live, hire, call, property } = await house(request), asha = await live("Asha Rao", 1), guard = await hire("Gopal Guard", "SecurityStaff");
  const rules = await call("GET", `operations/rules/${property.id}`);
  await call("PUT", `operations/rules/${property.id}`, { ...{ meals: rules.meals, laundry: rules.laundry }, visits: { hostApproval: true, managerApproval: true, opensAt: "00:00", closesAt: "23:59" } });
  const resident = await open(browser, baseURL, asha.email, true, true), r = ui(resident);
  await visit(resident, "Visitor Requests");
  const form = resident.locator(".rs-form");
  await form.getByLabel("Visitor name").fill("Meera Rao");
  await form.getByLabel("Visitor phone").fill("9000000055");
  await form.getByLabel("Visit date").fill(today());
  await form.getByLabel(/^Purpose/).fill("Family visit");
  await r.button("Submit request").click();
  await toast(resident, "Request submitted");

  const { open: go, button } = ui(page);
  await signIn(page, owner.email);
  await go("Work");
  await expect(stat(page, "Visitors to approve")).toContainText("1");
  await button("Answer visitors").click();
  await button("Approve Meera Rao").click();
  await toast(page, "Meera Rao: approved");

  await resident.reload();
  await visit(resident, "Visitor Requests");
  await r.button("Show pass").click();
  await expect(resident.getByAltText("Pass for Meera Rao")).toBeVisible();
  const code = (await resident.locator(".ticket .code").textContent())!;
  await resident.screenshot({ path: shot("phase4-visitor-pass") });

  const gate = await open(browser, baseURL, guard.email, false, true), g = ui(gate);
  await gate.getByRole("button", { name: "Open menu" }).click();
  await g.open("Visitors");
  await gate.getByLabel("Pass code").fill(code.toLowerCase());
  await g.button("Check pass").click();
  await expect(gate.locator(".pass")).toContainText("Meera Rao");
  await gate.screenshot({ path: shot("phase4-gate"), fullPage: true });
  await g.button("Check in").click();
  await expect(gate.locator(".pass")).toContainText("Checked in");
  await expect(gate.getByRole("row", { name: /Meera Rao/ })).toBeVisible();
  await g.button("Check out").click();
  await expect(gate.locator(".pass").getByRole("alert")).toBeVisible();
  await expect(g.button("Check in")).toHaveCount(0);

  // Somebody at the door without a pass waits until the resident says yes.
  await g.button("Add new").click();
  await g.input("name").fill("Walk In");
  await g.input("phone").fill("9000000066");
  await g.input("host").selectOption({ index: 1 });
  await g.button("Save").click();
  await toast(gate, "Saved. The resident has been asked.");
  await resident.reload();
  await r.button("Answer Walk In").click();
  await r.button("Let them in").click();
  await toast(resident, "Your visitor can come in");
});

test("Supplies bought on credit become one bill and one expense", async ({ page, request }) => {
  test.setTimeout(120_000);
  const { owner } = await house(request), { open: go, button, input, act } = ui(page), dialog = page.locator("#editor");
  await signIn(page, owner.email);
  await go("Vendors");
  await button("Add new").click();
  await input("name").fill("Fresh Foods");
  await input("category").fill("Groceries");
  await input("phone").fill("9000011111");
  await button("Save").click();
  await toast(page, "Saved successfully");
  await go("Inventory");
  await button("Add new").click();
  await input("name").fill("Floor cleaner");
  await input("category").selectOption("Housekeeping");
  await input("unit").fill("litre");
  await input("minimum").fill("5");
  await button("Save").click();
  await expect(page.getByRole("row", { name: /Floor cleaner/ })).toContainText("Low");
  await act("Floor cleaner", "Buy");
  await input("quantity").fill("20");
  await dialog.getByLabel("Payment").selectOption("Credit");
  await input("amount").fill("1800");
  await input("vendorId").selectOption({ label: "Fresh Foods" });
  await input("billNumber").fill("FF-9");
  await button("Save purchase").click();
  await toast(page, "Purchase recorded");
  await expect(page.getByRole("row", { name: /Floor cleaner/ })).toContainText("Enough");
  await act("Floor cleaner", "Use");
  await dialog.getByLabel("Quantity in litre").fill("2");
  await button("Take from stock").click();
  await toast(page, "Taken from stock");
  await expect(page.getByRole("row", { name: /Floor cleaner/ })).toContainText("18 litre");
  await button("Movements").click();
  await expect(page.getByRole("row", { name: /Used/ })).toContainText("-2 litre");
  await page.screenshot({ path: shot("phase4-movements"), fullPage: true });

  await go("Vendors");
  await button("Bills").click();
  await page.getByRole("row", { name: /FF-9/ }).getByRole("button", { name: "Open" }).click();
  if (await button("Approve bill").count()) { await button("Approve bill").click(); await toast(page, "Bill approved"); await page.getByRole("row", { name: /FF-9/ }).getByRole("button", { name: "Open" }).click(); }
  await input("method").selectOption("UPI");
  await button("Save payment").click();
  await toast(page, "Payment recorded");
  await expect(page.getByRole("row", { name: /FF-9/ })).toContainText("Paid");
  await go("Expenses");
  await expect(page.locator("tbody tr")).toHaveCount(1);
  await expect(page.locator("tbody")).toContainText("₹1,800");

  // A work order has its own bill, and a rating when it is done.
  await go("Vendors");
  await act("Fresh Foods", "Order work");
  await input("title").fill("Deep clean the kitchen");
  await button("Save order").click();
  await toast(page, "Work order saved");
  await button("Work orders").click();
  await page.getByRole("row", { name: /Deep clean/ }).getByRole("button", { name: "Open" }).click();
  await button("Finish").click();
  await input("note").fill("All done");
  await button("Finish").last().click();
  await toast(page, "Work order updated");
  await page.getByRole("row", { name: /Deep clean/ }).getByRole("button", { name: "Open" }).click();
  await button("Rate the work").click();
  await button("Save rating").click();
  await toast(page, "Rating saved");
  await button("Vendors").last().click();
  await expect(page.getByRole("row", { name: /Fresh Foods/ })).toContainText("5 of 5");
});

test("Attendance, leave and salaries are kept for each person", async ({ page, request, browser, baseURL }) => {
  test.setTimeout(120_000);
  const { owner, hire } = await house(request), mohan = await hire("Mohan Das", "MaintenanceStaff");
  const staff = await open(browser, baseURL, mohan.email, false, true), s = ui(staff);
  await s.button("Check in").click();
  await toast(staff, "Checked in");
  await expect(s.button("Check out")).toBeVisible();
  await s.button("Ask for leave").click();
  await staff.getByLabel("First day").fill(today(3));
  await staff.getByLabel("Last day").fill(today(4));
  await staff.getByLabel("Reason").fill("Family event");
  await s.button("Send request").click();
  await toast(staff, "Leave requested");
  await staff.screenshot({ path: shot("phase4-my-work"), fullPage: true });

  const { open: go, button, input, act } = ui(page);
  await signIn(page, owner.email);
  await go("Staff");
  await act("Mohan", "Edit");
  await page.getByLabel("Sunday").check();
  await page.getByLabel("Electrical").check();
  await button("Save").click();
  await toast(page, "Saved successfully");
  await button("Shifts").click();
  await button("New shift").click();
  await input("name").fill("Morning");
  await input("startsAt").fill("07:00");
  await input("endsAt").fill("15:00");
  await button("Save").click();
  await toast(page, "Shift saved");
  await button("Leave").click();
  await button("Answer").click();
  await button("Approve").click();
  await toast(page, "Leave approved");
  await button("Attendance").click();
  await expect(page.getByLabel("Attendance of Mohan Das")).toHaveValue("Present");
  await page.getByLabel("Attendance of Mohan Das").selectOption("Half day");
  await button("Save attendance").click();
  await toast(page, "Attendance saved");
  await button("Salaries").click();
  await button("Record salary for Mohan Das").click();
  await page.getByLabel(/^Deductions/).fill("500");
  await input("method").selectOption("Bank transfer");
  await expect(page.locator("#editor")).toContainText("₹14,500 to pay");
  await button("Save").click();
  await toast(page, "Salary recorded as an expense");
  await expect(page.getByRole("row", { name: /Mohan Das/ })).toContainText("₹14,500");
  await expect(button("Record salary for Mohan Das")).toHaveCount(0);
  await page.screenshot({ path: shot("phase4-salaries"), fullPage: true });
  await go("Expenses");
  await expect(page.locator("tbody tr")).toHaveCount(1);
});

test("Cleaning is planned, and work is assigned and approved from one place", async ({ page, request, browser, baseURL }) => {
  test.setTimeout(120_000);
  const { owner, hire, call, property } = await house(request), hema = await hire("Hema Clean", "HousekeepingStaff");
  const { open: go, button, input } = ui(page), dialog = page.locator("#editor");
  await signIn(page, owner.email);
  await go("Housekeeping");
  await button("Schedules").click();
  await button("Suggest a cleaning plan").click();
  await button("Add schedules").click();
  await toast(page, /schedules? added/);
  await expect(page.locator("tbody tr").first()).toContainText("Active");

  for (const subject of ["Move the chairs", "Count the keys"]) await call("POST", "records/tasks", { propertyId: property.id, data: { subject, priority: "High", date: today() } });
  await go("Work");
  await button("New task").click();
  await input("subject").fill("Check the exit lights");
  await input("checklist").fill("Ground floor");
  await input("approval").check();
  await button("Save").click();
  await toast(page, "Task added");
  await expect(dialog).toContainText("Checklist, 0 of 1 done");
  await page.keyboard.press("Escape");
  await button("All open").click();
  for (const subject of ["Move the chairs", "Count the keys", "Check the exit lights"]) await page.getByLabel(`Select ${subject}`).check();
  await button("Assign selected").click();
  await input("userId").selectOption(String(hema.userId));
  await button("Assign").click();
  await toast(page, "Assigned");
  await expect(page.getByRole("row", { name: /Count the keys/ })).toContainText("Hema Clean");
  await page.screenshot({ path: shot("phase4-work"), fullPage: true });

  const staff = await open(browser, baseURL, hema.email), s = ui(staff);
  await staff.getByRole("row", { name: /Check the exit lights/ }).getByRole("button", { name: "Open" }).click();
  await staff.locator("#editor").getByLabel("Ground floor").check();
  await expect(staff.locator("#editor").getByText("Checklist, 1 of 1 done")).toBeVisible();
  await s.button("Finish").click();
  await toast(staff, "Finished. A manager will approve it.");
  await expect(s.button("Approve")).toHaveCount(0);

  await page.reload();
  await go("Work");
  await button("To approve").click();
  await page.getByRole("row", { name: /Check the exit lights/ }).getByRole("button", { name: "Open" }).click();
  await button("Approve").click();
  await toast(page, "Task updated");
  await page.keyboard.press("Escape");
  await go("Operations reports");
  await expect(page.getByRole("heading", { name: "Operations reports" })).toBeVisible();
  await page.getByRole("combobox", { name: /Report/ }).first().selectOption({ label: "Staff performance" });
  await expect(page.getByRole("row", { name: /Hema Clean/ })).toBeVisible();
  const file = page.waitForEvent("download");
  await page.getByRole("button", { name: /Excel/ }).click();
  expect((await file).suggestedFilename()).toMatch(/\.xlsx$/);
});

test("Damage found at checkout is approved and added to the settlement", async ({ page, request }) => {
  test.setTimeout(120_000);
  const { owner, live } = await house(request), asha = await live("Asha Rao", 1);
  const { open: go, button, input } = ui(page), dialog = page.locator("#editor");
  await signIn(page, owner.email);
  await go("Assets");
  await button("Room inspections").click();
  await button("New inspection").click();
  await dialog.getByLabel("Room", { exact: true }).selectOption({ label: "101" });
  await dialog.getByLabel("Kind", { exact: true }).selectOption("Checkout");
  await input("residentId").selectOption(String(asha.id));
  await dialog.getByLabel("Condition of Cupboard").selectOption("Damaged");
  await dialog.getByLabel("Charge for Cupboard").fill("900");
  await page.screenshot({ path: shot("phase4-inspection"), fullPage: true });
  await button("Save inspection").click();
  await button("Approve charge").click();
  await toast(page, "Approved. The charge goes into the final settlement.");
  await page.keyboard.press("Escape");
  await go("Settlements");
  await button("Prepare a settlement").click();
  await input("residentId").selectOption(String(asha.id));
  await button("Work out the settlement").click();
  await expect(dialog).toContainText("Cupboard");
  await expect(dialog).toContainText("₹900");
});
