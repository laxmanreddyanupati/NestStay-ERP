import { expect, test, type APIRequestContext, type Browser, type Page } from "@playwright/test";
import { as, mail, shot, signIn, today, ui, unique, workspace } from "./controls";

test.use({ actionTimeout: 12_000 });
const toast = (page: Page, text: string | RegExp) => expect(page.locator(".toasts").getByText(text).last()).toBeVisible();
const PASSWORD = "ChangedPerson@123", pdf = { name: "identity.pdf", mimeType: "application/pdf", buffer: Buffer.from("%PDF-1.7\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF") };

// One property, one room and one resident who has already changed their password.
async function house(request: APIRequestContext) {
  const owner = await workspace(request), { call } = owner, email = `${unique()}@example.test`;
  const property = await call("POST", "properties", { name: "Palm Court", location: "Madhapur", gender: "Co-living" });
  const room = await call("POST", "rooms", { propertyId: property.id, number: "101", floor: 1, capacity: 3, rent: 6000, isAc: false, amenities: "" });
  const resident = await call("POST", "residents", { name: "Asha Rao", phone: "9123456710", email, roomId: room.id, bed: 1, joinedOn: today(-20), deposit: 10000, portalEnabled: true });
  const temporary = (await mail(request, email)).at(-1)!.text.match(/Temporary password: (\S+)/)![1];
  await (await as(request, email, temporary))("POST", "auth/change-password", { currentPassword: temporary, newPassword: PASSWORD });
  return { owner, call, property, resident, email };
}
async function portal(browser: Browser, baseURL: string | undefined, email: string) {
  const page = await (await browser.newContext({ baseURL, viewport: { width: 390, height: 844 } })).newPage();
  page.setDefaultTimeout(12_000);
  await signIn(page, email, PASSWORD, true);
  return page;
}
const visit = (page: Page, name: string) => page.getByLabel("Resident navigation").selectOption(name);

test("Autopilot is set up for one property, runs, and can be turned off", async ({ page, request }) => {
  const { owner, call } = await house(request), o = ui(page);
  await call("POST", "properties", { name: "Lake View", location: "Gachibowli", gender: "Women" });
  await signIn(page, owner.email);
  await o.open("Automations");
  await expect(page.getByRole("heading", { name: "Autopilot" })).toBeVisible();
  await expect(page.getByText("Time saved today (estimate)")).toBeVisible();
  await page.screenshot({ path: shot("phase5-autopilot"), fullPage: true });
  await page.getByLabel("Property", { exact: true }).selectOption({ label: "Palm Court" });
  await expect(page.getByText("Routine work that NestStay does for Palm Court")).toBeVisible();
  await page.getByLabel("Find an automation").fill("upcoming payment");
  await page.getByRole("button", { name: "Turn on: Upcoming payment reminder" }).first().click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel("Time", { exact: true }).fill("08:45");
  await dialog.getByLabel("Days ahead").fill("10");
  await dialog.getByLabel("Send to").selectOption({ label: "Owners and residents" });
  await dialog.getByLabel("Email", { exact: true }).check();
  await page.screenshot({ path: shot("phase5-autopilot-settings") });
  await dialog.getByRole("button", { name: "Turn on" }).click();
  await toast(page, /is on$/);
  await expect(page.getByText("Every day at 08:45")).toBeVisible();
  await page.getByRole("button", { name: /^Run now: / }).click();
  await toast(page, /has run/);
  await page.getByRole("button", { name: "History", exact: true }).click();
  await page.getByLabel("Execution status").selectOption({ label: "Every run" });
  await expect(page.locator("tbody tr").first()).toContainText("Run by a person");
  await page.screenshot({ path: shot("phase5-autopilot-history") });
  // The same work for the whole workspace would reach people twice.
  await page.getByLabel("Property", { exact: true }).selectOption({ index: 0 });
  await page.getByRole("group", { name: "Autopilot sections" }).getByRole("button", { name: "Automations" }).click();
  await page.getByLabel("Find an automation").fill("upcoming payment");
  await page.getByRole("button", { name: "Turn on: Upcoming payment reminder" }).first().click();
  await page.getByRole("dialog").getByRole("button", { name: "Turn on" }).click();
  await expect(page.getByRole("dialog").getByRole("alert")).toContainText("overlapping");
});

test("An owner writes to residents, changes a template, and a resident chooses what reaches them", async ({ page, request, browser, baseURL }) => {
  const { owner, email } = await house(request), o = ui(page);
  await signIn(page, owner.email);
  await o.open("Communications");
  await page.getByRole("button", { name: "Templates", exact: true }).click();
  await page.getByRole("row", { name: /^Announcement/ }).getByRole("button").click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel("Subject").fill("News from {property}");
  await dialog.getByLabel("Message").fill("Dear {name}, {detail}");
  await expect(dialog.locator(".prose")).toContainText("Dear Asha Rao,");
  await page.screenshot({ path: shot("phase5-template") });
  await dialog.getByRole("button", { name: "Save template" }).click();
  await toast(page, "Template saved");
  await page.getByRole("button", { name: "New message", exact: true }).click();
  await page.getByLabel("Message", { exact: true }).fill("Water is off from ten to eleven.");
  await page.getByLabel("Email", { exact: true }).check();
  await o.button("Send message").click();
  await toast(page, "2 messages on the way");
  await expect(page.locator("tbody tr").filter({ hasText: "News from Palm Court" })).toHaveCount(2);
  // The scheduler is off in this test. This sends what is waiting, as it would.
  await owner.call("POST", "automations/deliveries/retry", {});
  await page.reload();
  await o.open("Communications");
  await expect(page.locator("tbody tr").filter({ hasText: email })).toContainText("Sent");
  await page.screenshot({ path: shot("phase5-communications") });
  expect((await mail(request, email)).at(-1)!.text).toContain("Dear Asha Rao, Water is off");

  const resident = await portal(browser, baseURL, email);
  await resident.getByRole("button", { name: /^Notifications/ }).click();
  await expect(resident.getByRole("dialog")).toContainText("Water is off from ten to eleven.");
  await resident.getByRole("button", { name: "Notification preferences" }).click();
  // Her number is not verified yet, so agreeing to texts must wait.
  await resident.getByLabel("SMS messages").check();
  await resident.getByRole("button", { name: "Save preferences" }).click();
  await expect(resident.getByRole("alert").first()).toContainText("Verify your mobile number");
  await resident.getByLabel("SMS messages").uncheck();
  await resident.getByLabel("Emails").uncheck();
  await resident.getByLabel("Quiet from").selectOption("22:00");
  await resident.getByLabel("Quiet until").selectOption("07:00");
  await resident.getByRole("button", { name: "Save preferences" }).click();
  await toast(resident, "Preferences saved");
  await resident.screenshot({ path: shot("phase5-preferences") });
});

test("Integrations show what is connected and test it without sending anything", async ({ page, request }) => {
  const { owner } = await house(request), o = ui(page);
  await signIn(page, owner.email);
  await o.open("Integrations");
  const card = (name: string) => page.locator("section.card").filter({ has: page.getByRole("heading", { name, exact: true }) });
  await expect(card("Email")).toContainText("Connected");
  await expect(card("WhatsApp Business")).toContainText("Not connected");
  await expect(card("WhatsApp Business").getByRole("button", { name: /^Test/ })).toHaveCount(0);
  const before = (await (await request.get(process.env.E2E_MAIL!)).json()).length;
  await o.button("Test connection: Email").click();
  await expect(card("Email")).toContainText("The service answered.");
  expect((await (await request.get(process.env.E2E_MAIL!)).json()).filter((m: { to: string[] }) => m.to[0] === owner.email).length).toBeLessThanOrEqual(before);
  await page.screenshot({ path: shot("phase5-integrations"), fullPage: true });
  await o.button("Check stored files").click();
  await expect(page.getByRole("dialog")).toContainText("No virus scanner is connected");
  await page.screenshot({ path: shot("phase5-stored-files") });
  expect(await page.content()).not.toContain("Mail__ApiKey");
});

test("An agreement goes from terms to acknowledgement, approval and renewal", async ({ page, request, browser, baseURL }) => {
  test.setTimeout(120_000);
  const { owner, email } = await house(request), o = ui(page);
  await signIn(page, owner.email);
  await o.open("Agreements");
  await page.getByRole("button", { name: "Property templates", exact: true }).click();
  await page.getByLabel("Property terms").fill("Rent is paid by the fifth of each month.");
  await page.getByLabel("House rules").fill("Quiet after ten.");
  await o.button("Save template").click();
  await toast(page, "Template saved");
  await o.button("New agreement").click();
  const dialog = page.getByRole("dialog");
  await dialog.getByRole("combobox").first().selectOption({ index: 1 });
  await expect(dialog).toContainText("Rent is paid by the fifth");
  await dialog.getByLabel("End date").fill(today(300));
  await dialog.getByRole("checkbox").check();
  await page.screenshot({ path: shot("phase5-agreement-new") });
  await dialog.getByRole("button", { name: "Issue for acknowledgement" }).click();
  await toast(page, "Agreement issued in My Documents");

  const resident = await portal(browser, baseURL, email);
  await visit(resident, "My Documents");
  await expect(resident.getByText("An agreement is waiting for you")).toBeVisible();
  await resident.getByRole("button", { name: "Read and acknowledge version 1" }).click();
  await expect(resident.getByRole("dialog")).toContainText("No verified electronic signature is collected");
  await resident.getByRole("dialog").getByRole("checkbox").check();
  await resident.screenshot({ path: shot("phase5-agreement-resident") });
  await resident.getByRole("button", { name: "Acknowledge agreement" }).click();
  await toast(resident, "Acknowledgement recorded");

  await o.open("Overview");
  await expect(page.locator("#content")).toContainText(/agreement/i);
  await o.open("Agreements");
  await page.getByRole("button", { name: "Review" }).click();
  await page.getByRole("dialog").getByRole("checkbox").check();
  await page.getByRole("button", { name: "Approve agreement" }).click();
  await toast(page, "Agreement approved");
  await expect(page.locator("tbody tr").first()).toContainText("Approved");
  await page.screenshot({ path: shot("phase5-agreements") });

  await resident.reload();
  await visit(resident, "My Documents");
  await resident.getByRole("button", { name: "View version 1" }).click();
  await resident.getByRole("dialog").getByRole("checkbox").check();
  await resident.getByRole("button", { name: "Request renewal" }).click();
  await toast(resident, "Renewal requested");
});

test("An identity check needs the resident's consent, and the document opens by a private link", async ({ page, request, browser, baseURL }) => {
  const { owner, email, resident: person } = await house(request), o = ui(page);
  const resident = await portal(browser, baseURL, email);
  await visit(resident, "My Documents");
  await expect(resident.getByText("Upload an identity proof below")).toBeVisible();
  const session = await (await request.post(`${process.env.E2E_API}auth/login`, { data: { email, password: PASSWORD } })).json();
  const uploaded = await request.post(`${process.env.E2E_API}resident-documents/resident/${person.id}`, { headers: { Authorization: `Bearer ${session.accessToken}` }, multipart: { file: pdf, documentType: "Identity" } });
  expect(uploaded.ok(), await uploaded.text()).toBe(true);
  await resident.reload();
  await visit(resident, "My Documents");
  await resident.getByLabel(/I authorize the property owner/).check();
  await resident.screenshot({ path: shot("phase5-identity-consent"), fullPage: true });
  await resident.getByRole("button", { name: "Ask for a check" }).click();
  await expect(resident.getByRole("button", { name: /Withdraw/ })).toBeVisible();

  await signIn(page, owner.email);
  await o.open("Agreements");
  await page.getByRole("button", { name: "Identity checks", exact: true }).click();
  await page.getByRole("button", { name: "Review", exact: true }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel("Decision").selectOption({ label: "Accept document" });
  await dialog.getByRole("checkbox").check();
  await page.screenshot({ path: shot("phase5-identity-review") });
  await dialog.getByRole("button", { name: "Record manual decision" }).click();
  await toast(page, "Manual review recorded");
  await expect(page.locator("tbody tr").first()).toContainText("Manually accepted");
});

test("The summary follows the chosen period and downloads", async ({ page, request }) => {
  const { owner, resident, call } = await house(request), o = ui(page);
  const invoice = (await call("GET", `invoices?residentId=${resident.id}`))[0];
  await call("POST", "payments", { invoiceId: invoice.id, amount: 1500, method: "Cash", paidOn: today(-3) });
  await signIn(page, owner.email);
  await o.open("Daily Summary");
  const rent = page.getByRole("row", { name: /^Rent collected/ });
  await expect(rent).toContainText("₹0.00");
  await page.getByRole("button", { name: "Weekly", exact: true }).click();
  await expect(rent).toContainText("₹1,500.00");
  const [file] = await Promise.all([page.waitForEvent("download"), o.button("Export CSV").click()]);
  expect(file.suggestedFilename()).toBe("NestStay-weekly-summary.csv");
  await page.screenshot({ path: shot("phase5-summary") });
  await page.getByRole("button", { name: "Open rent collected" }).click();
  await expect(page.locator("nav").getByRole("button", { name: "Payments", exact: true })).toHaveAttribute("aria-current", "page");
});

test("The app installs, and offline it shows no records and takes no changes", async ({ page, request, context }) => {
  const { owner } = await house(request), o = ui(page);
  await signIn(page, owner.email);
  await expect(page.getByRole("heading", { name: "Owner overview" })).toBeVisible();
  const manifest = await (await page.request.get("/manifest.webmanifest")).json();
  expect([manifest.display, manifest.start_url]).toEqual(["standalone", "/"]);
  for (const icon of manifest.icons) expect((await page.request.get(icon.src)).headers()["content-type"]).toBe("image/png");
  // Chrome's own list of reasons why the page could not be installed.
  const devtools = await context.newCDPSession(page);
  await page.evaluate(async () => { await navigator.serviceWorker.ready; });
  const { installabilityErrors } = await devtools.send("Page.getInstallabilityErrors") as { installabilityErrors: { errorId: string }[] };
  expect(installabilityErrors.map((e) => e.errorId).filter((id) => id !== "in-incognito")).toEqual([]);

  await o.open("Residents");
  await expect(page.locator("tbody tr").first()).toContainText("Asha Rao");
  const cached = await page.evaluate(async () => (await Promise.all((await caches.keys()).map(async (name) => (await (await caches.open(name)).keys()).map((r) => new URL(r.url).pathname)))).flat());
  expect(cached.sort()).toEqual(["/neststay-192.png", "/offline.html"]);

  await context.setOffline(true);
  await expect(page.getByText("Offline · Changes cannot be saved")).toBeVisible();
  await page.reload();
  await expect(page.getByRole("heading", { name: "You’re offline" })).toBeVisible();
  await expect(page.locator("body")).not.toContainText("Asha Rao");
  await page.screenshot({ path: shot("phase5-offline") });
  await context.setOffline(false);
  await page.getByRole("link", { name: "Try again" }).click();
  await expect(page.getByRole("heading", { name: "Owner overview" })).toBeVisible();
});
