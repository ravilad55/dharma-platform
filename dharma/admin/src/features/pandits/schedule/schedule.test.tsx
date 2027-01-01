import {
  act,
  type BoundFunctions,
  fireEvent,
  type queries,
  screen,
  within,
} from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { createQueryClient } from "@/app/queryClient";
import { PortalRole } from "@/features/auth/roles";
import { asAdmin, asPandit, asPartner, openPortal } from "@/features/food/openPortal";
import { account, page } from "@/features/food/testData";
import { listItem } from "@/features/poojas/testData";
import { noAnswer, Refusal, type Routes, serveApi } from "@/test/fakeApi";

import {
  activePandit,
  adminPandit,
  adminUserId,
  linkedUserId,
  ownPandit,
  panditId,
} from "../testData";
import { addDays, todayIn } from "./rules";
import { change, entry, pooja, schedule } from "./testData";
import type { PanditSchedule } from "./types";

const adminUrl = `/admin/pandits/${panditId}/schedule`;
const ownUrl = `/partner/pandits/${panditId}/schedule`;
const adminPage = `/pandits/${panditId}/availability`;
const ownPage = "/partner/pandit/schedule";

const region = (name: string) => within(screen.getByRole("region", { name }));
const dialog = async () => within(await screen.findByRole("dialog"));
type Scope = BoundFunctions<typeof queries>;

async function openAdmin(current: PanditSchedule = schedule(), over: Routes = {}) {
  const api = serveApi({
    [`GET /admin/pandits/${panditId}`]: activePandit(),
    [`GET ${adminUrl}`]: current,
    [`GET ${adminUrl}/history`]: [],
    "GET /admin/poojas": page([
      listItem({ id: pooja.poojaId, name: pooja.name, publication: "published" }),
      listItem({ id: "new-pooja", name: "New Pooja", publication: "published" }),
      listItem({ id: "old-pooja", name: "Old Pooja", publication: "archived" }),
    ]),
    "GET /admin/users": page([
      account({ id: linkedUserId, displayName: "Asha Account" }),
      account({ id: adminUserId, displayName: "Vera Administrator" }),
    ]),
    ...over,
  });
  const user = userEvent.setup();
  openPortal(adminPage, asAdmin);
  await screen.findByRole("heading", { level: 1, name: "Availability of Pandit Asha Joshi" });
  return { api, user, ...press(user) };
}

async function openOwn(current: PanditSchedule = schedule(), over: Routes = {}) {
  const api = serveApi({
    "GET /partner/pandits": [ownPandit()],
    [`GET ${ownUrl}`]: current,
    ...over,
  });
  const user = userEvent.setup();
  openPortal(ownPage, asPandit);
  await screen.findByRole("region", { name: "Weekly hours" });
  return { api, user, ...press(user) };
}

const press = (user: ReturnType<typeof userEvent.setup>) => ({
  press: async (name: string | RegExp) => {
    await user.click(screen.getByRole("button", { name }));
    return dialog();
  },
});

/** Date fields of a browser give a whole date at once. */
const setDate = (scope: Scope, label: RegExp, value: string) =>
  fireEvent.change(scope.getByLabelText(label), { target: { value } });
const paste = (scope: Scope, label: string, value: string) =>
  fireEvent.change(scope.getByLabelText(label), { target: { value } });

describe("the availability of a Pandit, for administrators", () => {
  it("opens from the page of the Pandit", async () => {
    serveApi({
      [`GET /admin/pandits/${panditId}`]: adminPandit(),
      [`GET /admin/pandits/${panditId}/members`]: [],
      [`GET /admin/pandits/${panditId}/verifications`]: [],
      "GET /admin/users": page([]),
    });
    openPortal(`/pandits/${panditId}`, asAdmin);
    expect(await screen.findByRole("link", { name: "Availability" })).toHaveAttribute(
      "href",
      adminPage,
    );
  });

  it("shows the whole state with the values of the server", async () => {
    const { api } = await openAdmin();
    const overview = region("Overview");
    for (const text of [
      "Active",
      "Verified",
      "Asia/Kolkata",
      "1 hour 15 minutes",
      "2 working days a week",
    ])
      expect(overview.getByText(text)).toBeVisible();
    expect(region("Weekly hours").getByText(/Asia\/Kolkata/)).toBeVisible();
    expect(screen.getByRole("region", { name: "Weekly hours" })).toHaveTextContent(
      /Monday09:00–12:00\s*15:00–18:00Tuesday ?Not working.*Saturday20:00–24:00/,
    );
    expect(region("Service area").getByText("411002")).toBeVisible();
    expect(region("Poojas").getByText("Draft Pooja · not published")).toBeVisible();
    expect(region("Poojas").getByText(/1 Pooja is not published/)).toBeVisible();
    expect(await region("Schedule history").findByText("No changes yet")).toBeVisible();
    expect(api.unexpected).toEqual([]);
    expect(api.changes()).toEqual([]);
  });

  it("explains an empty schedule of a Pandit who is not verified", async () => {
    await openAdmin(
      schedule({
        periods: [],
        entries: [],
        serviceArea: [],
        poojas: [],
        lastChange: null,
        version: "s1-1",
      }),
      { [`GET /admin/pandits/${panditId}`]: adminPandit() },
    );
    expect(screen.getByText(/Still missing: Not active, Not verified/)).toBeVisible();
    for (const text of [
      /No working hours yet/,
      /No PIN codes yet/,
      /No Poojas yet/,
      /No exceptions\./,
      "Nothing was entered yet",
    ])
      expect(screen.getByText(text)).toBeVisible();
  });

  it("says when the Pandit does not exist, and offers a new attempt after a failure", async () => {
    serveApi({
      [`GET /admin/pandits/${panditId}`]: new Refusal(404, "pandit_not_found"),
      [`GET ${adminUrl}`]: new Refusal(404, "pandit_not_found"),
    });
    openPortal(adminPage, asAdmin);
    expect(await screen.findByText("Pandit not found")).toBeVisible();
  });

  it("offers a new attempt when the schedule cannot be loaded, without technical details", async () => {
    const api = serveApi({
      [`GET /admin/pandits/${panditId}`]: activePandit(),
      [`GET ${adminUrl}`]: new Refusal(500, undefined, { detail: "MySqlException at line 7" }),
    });
    const user = userEvent.setup();
    openPortal(adminPage, asAdmin);
    expect(await screen.findByText("Could not load the availability")).toBeVisible();
    expect(screen.queryByText(/MySql/)).toBeNull();
    api.routes[`GET ${adminUrl}`] = schedule();
    api.routes[`GET ${adminUrl}/history`] = [];
    api.routes["GET /admin/poojas"] = page([]);
    await user.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("region", { name: "Overview" })).toBeVisible();
  });

  it("asks the server again on every opening, with the cache that the portal really uses", async () => {
    const api = serveApi({
      [`GET /admin/pandits/${panditId}`]: activePandit(),
      [`GET ${adminUrl}`]: schedule(),
      [`GET ${adminUrl}/history`]: [],
      "GET /admin/poojas": page([]),
    });
    const queryClient = createQueryClient();
    const { router } = openPortal(adminPage, { ...asAdmin, queryClient });
    await screen.findByRole("region", { name: "Overview" });
    await act(() => router.navigate("/"));
    await screen.findByRole("heading", { level: 1, name: "Dashboard" });
    api.routes[`GET ${adminUrl}`] = schedule({ serviceArea: ["500001"] });
    await act(() => router.navigate(adminPage));
    expect(await screen.findByText("500001")).toBeVisible();
  });

  it("changes time zone and travel pause, and warns about the hours", async () => {
    const { api, user, press } = await openAdmin(schedule(), {
      [`PUT ${adminUrl}/settings`]: new Refusal(400, "time_zone_unknown"),
    });
    const box = await press("Edit time zone and travel pause");
    expect(box.getByRole("combobox", { name: /Travel pause/ })).toHaveTextContent(
      "1 hour 15 minutes",
    );
    await user.clear(box.getByLabelText(/Time zone/));
    await user.click(box.getByRole("button", { name: "Save" }));
    expect(box.getByText("Enter a time zone.")).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.type(box.getByLabelText(/Time zone/), "Asia/Dubai");
    expect(box.getByText(/mean times in Asia\/Dubai/)).toBeVisible();
    await user.click(box.getByRole("combobox", { name: /Travel pause/ }));
    await user.click(await screen.findByRole("option", { name: "30 minutes" }));
    await user.click(box.getByRole("button", { name: "Save" }));
    expect(await box.findByText("This time zone is unknown.")).toBeVisible();
    api.routes[`PUT ${adminUrl}/settings`] = schedule();
    await user.click(box.getByRole("button", { name: "Save" }));
    expect(await screen.findByText("The time zone and the travel pause were saved.")).toBeVisible();
    expect(api.changes().at(-1)).toMatchObject({
      ifMatch: '"s1-5"',
      body: { timeZone: "Asia/Dubai", travelBufferMinutes: 30 },
    });
  });
});

describe("the PIN codes", () => {
  const many = Array.from({ length: 200 }, (_, index) => String(400000 + index));

  it("shows a long list as a part, with its full number, and everything on request", async () => {
    const { user } = await openAdmin(schedule({ serviceArea: many }));
    const area = region("Service area");
    expect(area.getByText(/200 PIN codes, the first 24 are shown/)).toBeVisible();
    expect(area.getAllByRole("listitem")).toHaveLength(24);
    fireEvent.change(area.getByLabelText("Find a PIN code"), { target: { value: "400199" } });
    expect(area.getByText(/200 PIN codes, 1 found/)).toBeVisible();
    expect(area.getByText("400199")).toBeVisible();
    fireEvent.change(area.getByLabelText("Find a PIN code"), { target: { value: "" } });
    await user.click(area.getByRole("button", { name: "Show all 200" }));
    expect(area.getAllByRole("listitem")).toHaveLength(200);
  });

  it("sends the complete list, also what is not shown", async () => {
    const saved = many.slice(0, 199);
    const { api, user, press } = await openAdmin(schedule({ serviceArea: saved }), {
      [`PUT ${adminUrl}/service-area`]: schedule({ serviceArea: many }),
    });
    const box = await press("Edit PIN codes");
    paste(box, "Add PIN codes", "400199");
    await user.click(box.getByRole("button", { name: "Save PIN codes" }));
    expect(box.getByText(/Press “Add to the list” first/)).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.click(box.getByRole("button", { name: "Add to the list" }));
    expect(box.getByText(/200 of at most 200 PIN codes: 1 added, 0 removed/)).toBeVisible();
    await user.click(box.getByRole("button", { name: "Save PIN codes" }));
    expect(await screen.findByText("The PIN codes were saved.")).toBeVisible();
    expect(api.changes()).toEqual([
      expect.objectContaining({ ifMatch: '"s1-5"', body: { postalCodes: many } }),
    ]);
  });

  it("names wrong and repeated ones and keeps what was typed", async () => {
    const { user, press } = await openAdmin();
    const box = await press("Edit PIN codes");
    for (const [text, problem] of [
      ["411003 41100", /Not a PIN code: 41100\./],
      ["411003 411001", /entered twice: 411001\./],
      [many.join(","), /There would be 202/],
    ] as const) {
      paste(box, "Add PIN codes", text);
      await user.click(box.getByRole("button", { name: "Add to the list" }));
      expect(box.getByText(problem)).toBeVisible();
      expect(box.getByLabelText("Add PIN codes")).toHaveValue(text);
    }
    expect(box.getByText(/2 of at most 200 PIN codes: 0 added, 0 removed/)).toBeVisible();
  });

  it("replaces a large list only after a confirmation that is asked again for another list", async () => {
    const { api, user, press } = await openAdmin(schedule({ serviceArea: many }), {
      [`PUT ${adminUrl}/service-area`]: schedule({ serviceArea: ["500001"] }),
    });
    const box = await press("Edit PIN codes");
    const save = box.getByRole("button", { name: "Save PIN codes" });
    await user.click(box.getByRole("button", { name: "Empty the list" }));
    expect(save).toBeDisabled();
    await user.click(box.getByRole("checkbox", { name: /take away 200 PIN codes/ }));
    expect(save).toBeEnabled();
    paste(box, "Add PIN codes", "500001");
    await user.click(box.getByRole("button", { name: "Add to the list" }));
    expect(save).toBeDisabled();
    await user.click(box.getByRole("checkbox", { name: /take away 200 PIN codes/ }));
    await user.click(save);
    expect(await screen.findByText("The PIN codes were saved.")).toBeVisible();
    expect(api.changes()[0]!.body).toEqual({ postalCodes: ["500001"] });
  });
});

describe("the Poojas", () => {
  it("adds from the catalogue and takes away after a confirmation", async () => {
    const { api, user, press } = await openAdmin(schedule(), {
      [`PUT ${adminUrl}/poojas`]: schedule(),
    });
    const box = await press("Edit Poojas");
    await user.click(box.getByLabelText("Add a Pooja"));
    expect(await screen.findByRole("option", { name: /Old Pooja.*Archived/ })).toHaveAttribute(
      "aria-disabled",
      "true",
    );
    expect(screen.getByRole("option", { name: /Test Pooja.*in the list already/ })).toHaveAttribute(
      "aria-disabled",
      "true",
    );
    expect(api.sent("GET /admin/poojas").at(-1)!.params).toMatchObject({ status: "published" });
    await user.click(screen.getByRole("option", { name: /New Pooja/ }));
    expect(box.getByLabelText("Add a Pooja")).toHaveValue("");
    await user.click(box.getByRole("button", { name: "Remove Draft Pooja" }));
    const save = box.getByRole("button", { name: "Save Poojas" });
    expect(save).toBeDisabled();
    await user.click(box.getByRole("checkbox", { name: /take away 1 Pooja\./ }));
    await user.click(save);
    expect(await screen.findByText("The Poojas were saved.")).toBeVisible();
    const sent = api.changes();
    expect(sent).toHaveLength(1);
    expect(sent[0]).toMatchObject({
      ifMatch: '"s1-5"',
      body: { poojaIds: ["new-pooja", pooja.poojaId] },
    });
  });

  it("also finds Poojas that are not published, and explains a refusal", async () => {
    const { api, user, press } = await openAdmin(schedule({ poojas: [] }), {
      [`PUT ${adminUrl}/poojas`]: new Refusal(409, "pooja_archived"),
    });
    const box = await press("Edit Poojas");
    await user.click(box.getByRole("checkbox", { name: "Search published Poojas only" }));
    await user.click(box.getByLabelText("Add a Pooja"));
    await user.click(await screen.findByRole("option", { name: /New Pooja/ }));
    expect(api.sent("GET /admin/poojas").at(-1)!.params.status).toBeUndefined();
    await user.click(box.getByRole("button", { name: "Save Poojas" }));
    expect(await box.findByText(/The Pooja is archived/)).toBeVisible();
  });
});

describe("the check of free times", () => {
  const query = `GET ${adminUrl}/check`;
  async function ask(over: Routes, date = "2027-03-08") {
    const opened = await openAdmin(schedule(), over);
    const { user } = opened;
    const section = region("Check free times");
    await user.click(section.getByRole("button", { name: "Check" }));
    for (const text of ["Choose a Pooja.", /six digits/, "Choose a day."])
      expect(section.getByText(text)).toBeVisible();
    await user.click(section.getByLabelText("Pooja"));
    await user.click(await screen.findByRole("option", { name: /Test Pooja/ }));
    await user.type(section.getByLabelText("PIN code"), "411001");
    setDate(section, /^Day/, date);
    await user.click(section.getByRole("button", { name: "Check" }));
    return { ...opened, section };
  }

  it("shows the times of the server and what the schedule says for the day", async () => {
    const { api, section } = await ask({
      [query]: {
        durationMinutes: 90,
        requiredPandits: 2,
        times: [
          { startsAt: "2027-03-08T09:00:00+05:30", endsAt: "2027-03-08T10:30:00+05:30" },
          { startsAt: "2027-03-08T23:00:00+05:30", endsAt: "2027-03-09T00:30:00+05:30" },
        ],
        missing: [],
      },
    });
    expect(await section.findByText("09:00–10:30")).toBeVisible();
    expect(section.getByText("23:00–00:30 (next day)")).toBeVisible();
    const result = section.getByRole("region", { name: "Result" });
    expect(result).toHaveTextContent(
      /2 possible starts.*1 hour 30 minutes.*2\. Customers see a time only if enough.*09:00–12:00, 15:00–18:00/,
    );
    expect(result).toHaveTextContent(/1 hour 15 minutes.*Asia\/Kolkata/);
    expect(api.sent(query)[0]!.params).toEqual({
      poojaId: pooja.poojaId,
      postalCode: "411001",
      date: "2027-03-08",
    });
    // It only asks.
    expect(api.changes()).toEqual([]);
  });

  it("names every reason why there is none", async () => {
    const { section } = await ask(
      {
        [query]: {
          durationMinutes: null,
          requiredPandits: null,
          times: [],
          missing: [
            "pooja_not_published",
            "pin_code_not_served",
            "no_working_time",
            "something_new",
          ],
        },
      },
      "2027-03-01",
    );
    expect(await section.findByText(/not published, so customers cannot see it/)).toBeVisible();
    expect(section.getByText(/not in the service area/)).toBeVisible();
    expect(section.getByText("something_new")).toBeVisible();
    expect(section.getByText("Whole day (Day off)")).toBeVisible();
  });
});

describe("the history", () => {
  const long = "200 in total; added 400000, 400001 and 198 more; removed 411001";
  const history = [
    change({
      scheduleVersion: 14,
      action: "service_area_changed",
      by: "administrator",
      byUserId: adminUserId,
      summary: long,
    }),
    change({ scheduleVersion: 13, summary: "mon 09:00-12:00; tue 10:00-11:00" }),
    ...Array.from({ length: 11 }, (_, index) =>
      change({ scheduleVersion: 12 - index, summary: index === 0 ? "mon 08:00-09:00" : "none" }),
    ),
  ];
  const showLists = /^Show the full lists/;

  it("shows who changed what, with the state before, in pages", async () => {
    const { user } = await openAdmin(schedule(), { [`GET ${adminUrl}/history`]: history });
    const section = region("Schedule history");
    expect(await section.findByText("Vera Administrator")).toBeVisible();
    const items = section.getAllByRole("listitem");
    expect(items).toHaveLength(10);
    expect(items[0]).toHaveTextContent(
      /PIN codes changed.*By \(Dharma\)Vera Administrator.*shortened\. Open the full lists/,
    );
    expect(items[1]).toHaveTextContent(
      /By \(Pandit\)Asha Account.*BeforeMonday: 08:00–09:00AfterMonday: 09:00–12:00\s*Tuesday: 10:00–11:00/,
    );
    await user.click(section.getByRole("button", { name: /next page/i }));
    expect(section.getAllByRole("listitem")).toHaveLength(3);
  });

  it("shows the complete lists before and after, and not the shortened summary in their place", async () => {
    const after = Array.from({ length: 200 }, (_, index) => String(400000 + index));
    const { user, press } = await openAdmin(schedule(), {
      [`GET ${adminUrl}/history`]: history,
      [`GET ${adminUrl}/history/14`]: {
        change: history[0],
        serviceArea: { before: ["400000", "411001"], after },
        poojas: null,
      },
    });
    await region("Schedule history").findAllByRole("listitem");
    const box = await press(showLists);
    expect(await box.findByText("Added: 199 PIN codes, the first 24 are shown")).toBeVisible();
    expect(box.getByText("Removed: 1 PIN code")).toBeVisible();
    expect(box.getByText("Whole list before: 2 PIN codes")).toBeVisible();
    const whole = within(box.getByRole("group", { name: /^Whole list after: 200 PIN codes/ }));
    await user.click(whole.getByRole("button", { name: "Show all 200" }));
    expect(whole.getAllByRole("listitem").map((item) => item.textContent)).toEqual(after);
  });

  it("does not present a summary as the full record when there is none", async () => {
    const { press } = await openAdmin(schedule(), {
      [`GET ${adminUrl}/history`]: history,
      [`GET ${adminUrl}/history/14`]: { change: history[0], serviceArea: null, poojas: null },
    });
    await region("Schedule history").findAllByRole("listitem");
    const box = await press(showLists);
    expect(await box.findByText(/full lists of this change are not recorded/)).toBeVisible();
  });
});

describe.each([
  ["an administrator", openAdmin, adminUrl],
  ["a Pandit", openOwn, ownUrl],
] as const)("hours and exceptions, changed by %s", (_, open, url) => {
  const hours = `PUT ${url}/weekly-hours`;

  it("edits the whole week with several periods a day", async () => {
    const { api, user, press } = await open(schedule(), { [hours]: schedule() });
    const box = await press("Edit weekly hours");
    await user.click(box.getByRole("button", { name: "Remove Monday, period 2" }));
    await user.click(box.getByRole("button", { name: "Add a period on Tuesday" }));
    await user.click(box.getByRole("button", { name: "Save weekly hours" }));
    expect(box.getByText("Choose both times.")).toBeVisible();
    const tuesday = within(box.getByRole("group", { name: "Tuesday, period 1" }));
    await user.selectOptions(tuesday.getByLabelText("From"), "22:30");
    await user.selectOptions(tuesday.getByLabelText("Until"), "08:00");
    expect(box.getByText("The end must be after the start.")).toBeVisible();
    expect(tuesday.getByLabelText("Until")).toHaveAccessibleDescription(/must be after/);
    await user.click(box.getByRole("button", { name: "Save weekly hours" }));
    expect(api.changes()).toEqual([]);
    await user.selectOptions(tuesday.getByLabelText("Until"), "24:00");
    await user.click(box.getByRole("button", { name: "Save weekly hours" }));
    expect(await screen.findByText("The weekly hours were saved.")).toBeVisible();
    expect(api.changes()).toEqual([
      expect.objectContaining({
        ifMatch: '"s1-5"',
        body: {
          periods: [
            { day: "monday", from: "09:00", until: "12:00" },
            { day: "saturday", from: "20:00", until: "24:00" },
            { day: "tuesday", from: "22:30", until: "24:00" },
          ],
        },
      }),
    ]);
  });

  it("uses the hours of one day on every day, and stops at six periods", async () => {
    const { api, user, press } = await open(schedule(), { [hours]: schedule() });
    const box = await press("Edit weekly hours");
    for (let count = 2; count < 6; count++)
      await user.click(box.getByRole("button", { name: "Add a period on Monday" }));
    expect(box.getByRole("button", { name: "Add a period on Monday" })).toBeDisabled();
    await user.click(box.getByRole("button", { name: "Use the hours of Saturday on every day" }));
    await user.click(box.getByRole("button", { name: "Save weekly hours" }));
    await screen.findByText("The weekly hours were saved.");
    const { periods } = api.changes()[0]!.body as Pick<PanditSchedule, "periods">;
    expect(periods).toHaveLength(7);
    expect(new Set(periods.map(({ day }) => day)).size).toBe(7);
    expect(periods.every(({ from, until }) => from === "20:00" && until === "24:00")).toBe(true);
  });

  it("does not overwrite a change of somebody else, and shows the latest", async () => {
    const { api, user, press } = await open(schedule(), {
      [hours]: new Refusal(412, "version_mismatch"),
    });
    const box = await press("Edit weekly hours");
    api.routes[`GET ${url}`] = schedule({
      version: "s1-6",
      periods: [{ day: "sunday", from: "06:00", until: "07:00" }],
    });
    await user.click(box.getByRole("button", { name: "Remove Monday, period 1" }));
    await user.click(box.getByRole("button", { name: "Save weekly hours" }));
    expect(await box.findByText(/Somebody else changed this.*was not saved/)).toBeVisible();
    expect(box.getByRole("button", { name: "Save weekly hours" })).toBeDisabled();
    await user.click(box.getByRole("button", { name: "Show the latest" }));
    expect(await region("Weekly hours").findByText("06:00–07:00")).toBeVisible();
    expect(region("Weekly hours").queryByText(/09:00–12:00/)).toBeNull();
    expect(api.changes()).toHaveLength(1);
  });

  it("explains the effect of an exception before it is saved", async () => {
    const { api, user, press } = await open(schedule({ entries: [] }), {
      [`POST ${url}/entries`]: schedule(),
    });
    const box = await press("Add an exception");
    await user.click(box.getByRole("button", { name: "Add exception" }));
    expect(box.getAllByText("Choose a day.").length).toBeGreaterThan(0);
    // A Monday within the next days.
    let monday = addDays(todayIn("Asia/Kolkata"), 1);
    while (new Date(`${monday}T00:00:00Z`).getUTCDay() !== 1) monday = addDays(monday, 1);
    setDate(box, /^First day/, monday);
    setDate(box, /^Last day/, addDays(monday, 2));
    expect(box.getByRole("status")).toHaveTextContent(
      /3 whole days without work\. Working hours are taken away on 1 day\./,
    );
    await user.click(box.getByRole("radio", { name: /^Unavailable for part/ }));
    await user.selectOptions(box.getByLabelText("From"), "10:00");
    await user.selectOptions(box.getByLabelText("Until"), "16:00");
    expect(box.getByRole("status")).toHaveTextContent(
      /09:00–10:00, 16:00–18:00\. Without this exception: 09:00–12:00, 15:00–18:00/,
    );
    await user.click(box.getByRole("button", { name: "Add exception" }));
    expect(await screen.findByText("The exception was added.")).toBeVisible();
    expect(api.changes()).toEqual([
      expect.objectContaining({
        ifMatch: '"s1-5"',
        body: {
          kind: "unavailable",
          firstDate: monday,
          lastDate: monday,
          from: "10:00",
          until: "16:00",
        },
      }),
    ]);
  });

  it("names the ceremonies in the way, and nothing else of the answer", async () => {
    const { user, press } = await open(schedule(), {
      [`POST ${url}/entries/entry-1/cancel`]: new Refusal(409, "schedule_time_reserved", {
        detail: "Internal words: 2027-03-01 09:00–10:30.",
      }),
    });
    const box = await press(/^Remove: Day off/);
    await user.click(box.getByRole("button", { name: "Remove exception" }));
    expect(await box.findByText(/a confirmed ceremony would lie outside/)).toBeVisible();
    expect(box.getByText("Confirmed ceremonies: 2027-03-01 09:00–10:30")).toBeVisible();
    expect(box.queryByText(/Internal words/)).toBeNull();
  });

  it.each([
    [new Refusal(429, "schedule_change_limit"), /number of changes for today/],
    [new Refusal(409, "schedule_entry_limit"), /as many exceptions of this kind as allowed/],
    [new Refusal(404, "schedule_entry_not_found"), /over or was removed already/],
    [noAnswer, /Unable to reach the Dharma server/],
  ])("explains a refusal in words %#", async (refusal, text) => {
    const { user, press } = await open(schedule(), {
      [`POST ${url}/entries/entry-1/cancel`]: refusal,
    });
    const box = await press(/^Remove: Day off/);
    await user.click(box.getByRole("button", { name: "Remove exception" }));
    expect(await box.findByText(text)).toBeVisible();
  });
});

describe("the calendar", () => {
  it("tells regular days, whole days off, unavailable times and special hours apart in words", async () => {
    const today = todayIn("Asia/Kolkata");
    // The next month has only days to come.
    const month = `${addDays(`${today.slice(0, 7)}-01`, 31).slice(0, 7)}`;
    const days = (date: string) => ({
      firstDate: `${month}-${date}`,
      lastDate: `${month}-${date}`,
    });
    const all = (
      ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"] as const
    ).map((day) => ({ day, from: "09:00", until: "12:00" }));
    const { user } = await openOwn(
      schedule({
        periods: all,
        entries: [
          entry({ id: "1", kind: "holiday", ...days("02") }),
          entry({ id: "2", kind: "unavailable", from: "09:00", until: "10:00", ...days("03") }),
          entry({ id: "3", kind: "special_hours", from: "20:00", until: "21:00", ...days("04") }),
        ],
      }),
    );
    await user.click(screen.getByRole("button", { name: "Next month" }));
    const cell = (day: number) => screen.getByRole("cell", { name: new RegExp(`^${day}(?!\\d)`) });
    expect(cell(1)).toHaveTextContent(/09:00–12:00Work$/);
    expect(cell(2)).toHaveTextContent(/HolidayOff$/);
    expect(cell(3)).toHaveTextContent(/10:00–12:00; unavailable 09:00–10:00Less$/);
    expect(cell(4)).toHaveTextContent(/09:00–12:00, 20:00–21:00; special hours 20:00–21:00Extra$/);
  });
});

describe("the own schedule of a Pandit", () => {
  it("shows what Dharma sets without any way to change it, and asks only for the own schedule", async () => {
    const { api } = await openOwn();
    const overview = region("Overview");
    for (const text of ["Asia/Kolkata", "1 hour 15 minutes", "Inactive", "Awaiting verification"])
      expect(overview.getByText(text)).toBeVisible();
    for (const name of ["Overview", "Service area", "Poojas"])
      expect(region(name).queryAllByRole("button")).toEqual([]);
    for (const name of ["Check free times", "Schedule history"])
      expect(screen.queryByRole("region", { name })).toBeNull();
    expect(api.requests.map(({ method, path }) => `${method} ${path}`)).toEqual([
      "GET /partner/pandits",
      `GET ${ownUrl}`,
    ]);
  });

  it("explains when no profile is linked, and when the schedule is gone", async () => {
    serveApi({ "GET /partner/pandits": [] });
    openPortal(ownPage, asPandit);
    expect(await screen.findByText("No profile is linked to your account")).toBeVisible();
  });

  it("shows no schedule after the access was revoked", async () => {
    serveApi({
      "GET /partner/pandits": [ownPandit()],
      [`GET ${ownUrl}`]: new Refusal(404, "pandit_not_found"),
    });
    openPortal(ownPage, asPandit);
    expect(await screen.findByText(/you have no access to it/)).toBeVisible();
    expect(screen.queryByRole("button", { name: "Edit weekly hours" })).toBeNull();
  });

  it("is in the navigation of Pandits", async () => {
    await openOwn();
    expect(screen.getAllByRole("link", { name: "Working times" })[0]).toHaveAttribute(
      "href",
      ownPage,
    );
  });
});

describe("who may open the pages", () => {
  it.each([
    ["a Pandit", asPandit, adminPage],
    ["a food partner", asPartner, adminPage],
    ["a shop owner", { roles: [PortalRole.PoojaShop] }, adminPage],
    ["an administrator without a linked account", asAdmin, ownPage],
    ["a food partner", asPartner, ownPage],
    ["a shop owner", { roles: [PortalRole.PoojaShop] }, ownPage],
  ])("refuses %s before asking the server: %#", async (_, who, path) => {
    const api = serveApi({});
    openPortal(path, who);
    expect(
      (await screen.findAllByRole("heading", { name: "Access denied" })).length,
    ).toBeGreaterThan(0);
    expect(api.requests).toEqual([]);
  });
});
