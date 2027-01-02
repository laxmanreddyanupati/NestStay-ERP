import { expect, test } from "@playwright/test";
import { mail, PASSWORD, signIn, signInPlatform, today, totp, ui, unique, workspace } from "./controls";

test("An owner signs up, turns on two-step verification and recovers from a lost phone", async ({ page, request }) => {
  const email = `new-${unique()}@example.test`, { button } = ui(page);
  await page.goto("/");
  await button("Sign up as PG owner").click();
  for (const [label, value] of [["Full name", "Nila"], ["PG or business name", "Nila Homes"], ["Email", email], ["Password", PASSWORD], ["Confirm password", "different"]]) await page.getByLabel(label, { exact: true }).fill(value);
  await button("Sign up").click();
  await expect(page.getByRole("alert")).toContainText("Passwords must match");
  await page.getByLabel("Confirm password", { exact: true }).fill(PASSWORD);
  await button("Sign up").click();
  await expect(page.getByRole("status").filter({ hasText: "Check your inbox" })).toBeVisible();
  await expect.poll(async () => (await mail(request, email)).filter((entry) => entry.subject.includes("workspace")).length).toBeGreaterThan(0);
  const signupMessage = (await mail(request, email)).find((entry) => entry.subject.includes("workspace"));
  expect(signupMessage).toBeDefined();
  const signupLink = signupMessage!.text.match(/https?:\/\/[^\s]+#signup=[^\s]+/)![0];
  await page.goto(signupLink);
  await page.getByLabel("Password", { exact: true }).fill(PASSWORD);
  await page.getByLabel("Confirm password", { exact: true }).fill(PASSWORD);
  await button("Confirm workspace").click();
  await page.getByLabel("Password", { exact: true }).fill(PASSWORD);
  await button("Sign in").click();
  await expect(page.getByRole("heading", { name: "Setup guide" })).toBeVisible();

  await button("Account menu").click();
  await button("Security settings").click();
  await page.getByLabel("Your password").fill(PASSWORD);
  await button("Set up authenticator").click();
  await expect(page.getByRole("img", { name: /QR code/ })).toBeVisible();
  const key = (await page.locator(".setup-key").textContent())!;
  await page.getByLabel("6 digit code").fill("000000");
  await button("Turn on").click();
  await expect(page.getByRole("alert")).toContainText("not valid");
  await page.getByLabel("6 digit code").fill(totp(key));
  await button("Turn on").click();
  await expect(page.locator(".codes code")).toHaveCount(8);
  const codes = await page.locator(".codes code").allTextContents();
  await button("I have saved them").click();
  await expect(button("New recovery codes")).toBeVisible();

  const enter = async (code?: string) => {
    await button("Account menu").click();
    await button("Sign out").click();
    await expect(page.getByRole("heading", { name: "Welcome to NestStay" })).toBeVisible();
    await page.getByLabel("Email", { exact: true }).fill(email);
    await page.getByLabel("Password", { exact: true }).fill(PASSWORD);
    await button("Sign in").click();
    await expect(page.getByRole("alert")).toContainText("authenticator app");
    if (code) { await page.getByLabel("Authenticator or recovery code").fill(code); await button("Sign in").click(); }
  };
  await enter("999999");
  await expect(page.getByRole("alert")).toContainText("not valid");
  await page.getByLabel("Authenticator or recovery code").fill(totp(key));
  await button("Sign in").click();
  await expect(page.getByRole("heading", { name: "Setup guide" })).toBeVisible();
  await enter(codes[0]);
  await expect(page.getByRole("heading", { name: "Setup guide" })).toBeVisible();
});

test("A forgotten password is replaced through the emailed link, which works once", async ({ page, browser, request, baseURL }) => {
  const { email } = await workspace(request), { button } = ui(page);
  const other = await browser.newPage({ baseURL });
  await signIn(other, email);
  await expect(other.getByRole("heading", { name: "Setup guide" })).toBeVisible();
  await page.goto("/");
  await button("Forgot password?").click();
  await page.getByLabel("Email", { exact: true }).fill(email);
  await button("Send reset link").click();
  await expect(page.getByRole("status").filter({ hasText: "check your inbox" })).toBeVisible();
  await expect.poll(async () => (await mail(request, email)).filter((entry) => entry.text.includes("#reset=")).length).toBeGreaterThan(0);
  const link = (await mail(request, email)).find((entry) => entry.text.includes("#reset="))!.text.match(/http\S+#reset=\S+/)![0];
  const choose = async (password: string) => {
    await page.goto("about:blank");
    await page.goto(link);
    await page.getByLabel("New password", { exact: true }).fill(password);
    await page.getByLabel("Confirm password", { exact: true }).fill(password);
    await button("Save password").click();
  };
  await choose("Replaced@12345");
  expect(page.url()).not.toContain("reset=");
  await page.getByLabel("Password", { exact: true }).fill("Replaced@12345");
  await button("Sign in").click();
  await expect(page.getByRole("heading", { name: "Setup guide" })).toBeVisible();
  // The other device is told, not left on a broken screen.
  await other.locator("nav").getByRole("button", { name: "Rooms", exact: true }).click();
  await expect(other.getByRole("status").filter({ hasText: "You have been signed out" })).toBeVisible();
  await other.close();
  await choose("Again@12345678");
  await expect(page.getByRole("alert")).toContainText("invalid or expired");
});

test("A resident asks for access, activates by email, then signs in by mobile code", async ({ page, browser, request, baseURL }) => {
  const owner = await workspace(request), { button, open } = ui(page), email = `res-${owner.id}@example.test`, phone = "9" + String(Date.now()).slice(-9);
  const property = await owner.call("POST", "properties", { name: "Lakeside", location: "City", gender: "Women" });
  const room = await owner.call("POST", "rooms", { propertyId: property.id, number: "1", floor: 1, capacity: 2, rent: 5000, isAc: false });
  await owner.call("POST", "residents", { name: "Mira Rao", phone: `+91 ${phone.slice(0, 5)} ${phone.slice(5)}`, email, roomId: room.id, bed: 1, joinedOn: today(), deposit: 0 });

  const resident = await browser.newPage({ baseURL }), r = ui(resident);
  await resident.goto("/");
  await r.button("Resident Login").click();
  await r.button("Request access").click();
  await r.button("Use my email instead").click();
  await resident.getByLabel("Email", { exact: true }).fill(email);
  await r.button("Request access").click();
  await expect(resident.getByRole("status").filter({ hasText: "submitted for owner review" })).toBeVisible();

  await signIn(page, owner.email);
  await open("Account activation");
  await page.locator("tbody tr").filter({ hasText: "Mira Rao" }).getByRole("button", { name: "Approve" }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Approve" }).click();
  await expect(page.getByRole("status").filter({ hasText: `Activation link emailed to ${email}` })).toBeVisible();
  await expect(page.locator("body")).not.toContainText("reset=");

  await resident.goto("about:blank");
  await resident.goto((await mail(request, email))[0].text.match(/http\S+#reset=\S+/)![0]);
  await resident.getByLabel("New password", { exact: true }).fill("Resident@12345");
  await resident.getByLabel("Confirm password", { exact: true }).fill("Resident@12345");
  await r.button("Save password").click();
  await resident.getByLabel("Password", { exact: true }).fill("Resident@12345");
  await r.button("Sign in").click();
  await expect(resident.getByRole("heading", { name: "Hello, Mira" })).toBeVisible();

  await r.button("Account menu").click();
  await r.button("Sign out").click();
  await r.button("Resident Login").click();
  await r.button("Sign in with mobile OTP").click();
  await resident.getByLabel("Mobile number").fill(phone);
  await r.button("Send code").click();
  const code = (await resident.locator(".dev-code strong").textContent())!;
  await resident.getByLabel("6 digit code").fill(code === "123456" ? "654321" : "123456");
  await r.button("Verify and sign in").click();
  await expect(resident.getByRole("alert")).toContainText("invalid or expired");
  await resident.getByLabel("6 digit code").fill(code);
  await r.button("Verify and sign in").click();
  await expect(resident.getByRole("heading", { name: "Hello, Mira" })).toBeVisible();
  await resident.close();
});

test("The platform administrator sees workspaces, not their contents", async ({ page, request }) => {
  const owner = await workspace(request), { button } = ui(page);
  await owner.call("POST", "properties", { name: "Private House", location: "City", gender: "Men" });
  await signInPlatform(page);
  await expect(page.getByRole("heading", { name: "Platform overview" })).toBeVisible();
  await ui(page).open("Businesses");
  await page.getByRole("searchbox").fill(owner.id);
  await expect(page.locator("tbody tr")).toHaveCount(1);
  await expect(page.locator("tbody")).toContainText(`Workspace ${owner.id}`);
  await expect(page.locator("body")).not.toContainText("Private House");
  await expect(page.locator("nav").getByRole("button")).toHaveText(["Platform", "Businesses", "Platform analytics", "Subscription billing", "Plans", "Offers", "Tickets", "Platform news", "Enquiries", "System health", "Platform audit", "Team", "Platform settings", "Security"]);
  await ui(page).open("Team");
  await page.getByLabel("Account email").fill(owner.email);
  await button("Reset two-step verification").click();
  await expect(page.getByRole("alert")).toContainText("already off");
});
