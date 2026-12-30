import { test, expect } from "@playwright/test";

test("Graphical floor plan, occupancy and bed lifecycle", async ({ page, request }) => {
  const api = "http://localhost:5050/api/";
  const email = "floor-" + Date.now() + "@example.test";
  const password = "Plan!" + Date.now() + "x";
  const signup = await request.post(api + "auth/signup", {
    data: { name: "Plan Owner", workspace: "Garden Court", email, password },
  });
  expect(signup.status()).toBe(204);
  const session = await request.post(api + "auth/login", { data: { email, password } });
  const headers = { Authorization: "Bearer " + (await session.json()).accessToken };
  async function save(path: string, data: object, method = "POST") {
    const result = await request.fetch(api + path, { method, data, headers });
    expect(result.ok(), path + " " + result.status()).toBe(true);
    if (result.status() !== 204) return result.json();
  }

  const property = await save("properties", { name: "Garden Court", location: "Hyderabad" });
  const rooms = new Map<number, number>();
  for (const [index, capacity] of [2, 3, 1, 3, 2, 2, 4, 5, 6].entries()) {
    const number = index < 6 ? 101 + index : 195 + index;
    const room = await save("rooms", {
      propertyId: property.id, number: String(number), floor: index < 6 ? 1 : 2,
      capacity, rent: 12000 - 1000 * capacity, isAc: index % 3 !== 1, amenities: "Wi-Fi, wardrobe, study desk",
    });
    rooms.set(number, room.id);
  }
  const joinedOn = new Date().toISOString().slice(0, 10);
  const assignments: [number, number, string][] = [
    [101, 1, "Anika Rao"], [102, 1, "Mira Shah"], [102, 3, "Priya Das"],
    [103, 1, "Asha Roy"], [104, 2, "Riya Sen"], [105, 1, "Tara Iyer"], [106, 2, "Leela Jain"],
    [201, 1, "Nisha Roy"], [202, 2, "Diya Rao"], [203, 4, "Isha Das"],
  ];
  for (const [room, bed, name] of assignments) {
    await save("residents", { roomId: rooms.get(room), bed, name, phone: "9000000000", joinedOn, deposit: 15000 });
  }
  for (const [room, number, status, note] of [
    [102, 2, "Reserved", "Aditi Roy"], [104, 3, "Maintenance", "Replace frame"], [106, 1, "Inactive", ""],
  ] as const) {
    await save("rooms/" + rooms.get(room) + "/beds/" + number,
      { status, note, previousStatus: "Available", previousNote: "" }, "PUT");
  }
  await page.goto("/");
  const button = (name: string) => page.getByRole("button", { name, exact: true });
  const bed = (room: number, number: number, status: string) =>
    page.getByRole("button", { name: new RegExp("^Room " + room + ", bed " + number + ", " + status) });
  const drawer = page.getByRole("dialog");
  const input = (name: string) => drawer.locator('[name="' + name + '"]');
  const shot = async (name: string) => {
    await page.mouse.move(0, 0);
    await page.evaluate(() => document.fonts.ready);
    await page.screenshot({ path: "screenshots/floor-" + name + ".png", fullPage: true, animations: "disabled" });
  };
  await page.getByLabel("Email", { exact: true }).fill(email);
  await page.getByLabel("Password", { exact: true }).fill(password);
  await button("Sign in").click();
  await button("Floor plan").click();
  await expect(page.locator(".fp-bed")).toHaveCount(13);
  await expect(page.locator(".fp-legend")).toContainText("53.8% occupied");
  await shot("desktop");
  await bed(101, 1, "Occupied").click();
  await expect(drawer).toContainText("Anika Rao");
  await expect(drawer).toContainText("Outstanding balance");
  await shot("resident");
  await button("Close panel").click();
  await button("Occupancy").click();
  await expect(page.locator(".fp-metrics")).toContainText("28");
  await expect(page.locator(".fp-floors")).toContainText("7 / 13");
  await shot("occupancy");
  await button("Plan view").click();
  await button("Next floor").click();
  await expect(page.locator(".fp-bed")).toHaveCount(15);
  await button("Zoom in").click();
  await expect(button("Reset zoom")).toHaveText("120%");
  await button("Zoom out").click();
  await button("Fullscreen").click();
  await expect(button("Exit fullscreen")).toBeVisible();
  await button("Exit fullscreen").click();
  await button("Previous floor").click();
  await page.getByLabel("Filter rooms by status").selectOption("Reserved");
  await expect(page.locator(".fp-room:not([inert])")).toHaveCount(1);
  await button("Clear filter").click();
  for (const width of [820,390]) {
    await page.setViewportSize({ width, height: 900 });
    await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await shot(width === 390 ? "mobile" : "tablet");
  }
  await bed(101, 1, "Occupied").click();
  await expect(drawer).toContainText("Anika Rao");
  await button("Close panel").click();
  await page.setViewportSize({ width: 1440, height: 960 });
  await bed(101, 2, "Available").click();
  await button("Reserve bed").click();
  await input("note").fill("Guest");
  await button("Confirm reservation").click();
  await bed(101, 2, "Reserved").click();
  await button("Release bed").click();
  await button("Release bed").click();
  await bed(101, 2, "Available").click();
  await button("Block for maintenance").click();
  await button("Confirm maintenance").click();
  await bed(101, 2, "Maintenance").click();
  await button("Release bed").click();
  await button("Release bed").click();
  await bed(101, 2, "Available").click();
  await button("Admit resident").click();
  await input("name").fill("New Resident");
  await input("phone").fill("9000000010");
  await button("Confirm admission").click();
  await bed(101, 2, "Occupied").click();
  await button("Record payment").click();
  await button("Confirm payment").click();
  await expect(drawer).toHaveCount(0);
  await bed(101, 2, "Occupied").click();
  await expect(drawer).toContainText("Paid");
  await button("Extend stay").click();
  await input("expectedVacating").fill("2099-08-12");
  await button("Save stay").click();
  await expect(drawer).toHaveCount(0);
  await bed(101, 2, "Occupied").click();
  await expect(drawer).toContainText("2099");
  await button("Transfer room or bed").click();
  await input("roomId").selectOption(String(rooms.get(105)));
  await input("bed").selectOption("2");
  await button("Confirm transfer").click();
  await bed(105, 2, "Occupied").click();
  await button("Initiate checkout").click();
  await button("Confirm checkout").click();
  await expect(bed(105, 2, "Available")).toBeVisible();
  await button("Room 105 settings").click();
  await button("Allocation history").click();
  await expect(drawer).toContainText("Transferred in");
  await expect(drawer).toContainText("Checked out");
  await button("Close panel").click();
  await button("Add room").click();
  await input("number").fill("107");
  await input("capacity").selectOption("3");
  await input("rent").fill("9800");
  await button("Save room").click();
  await bed(107, 3, "Available").click();
  await button("Allocate bed").click();
  await input("residentId").selectOption({ label: "Anika Rao · Garden Court / 101 / Bed 1" });
  await button("Confirm allocation").click();
  await expect(bed(101, 1, "Available")).toBeVisible();
  await button("Room 107 settings").click();
  await button("Edit room").click();
  await input("floor").fill("2");
  await input("side").selectOption("North");
  await input("layout").selectOption("Paired");
  await input("amenities").fill("Wardrobe, Wi-Fi");
  await button("Save room").click();
  await expect(button("Room 107 settings")).toHaveCount(0);
  await button("Next floor").click();
  await expect(bed(107, 3, "Occupied")).toContainText("Anika Rao");
  await bed(107, 3, "Occupied").click();
  await button("Payment history").click();
  await expect(drawer).toContainText("No payments recorded");
});
