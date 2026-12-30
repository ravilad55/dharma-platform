import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { Refusal, type Routes, serveApi } from "@/test/fakeApi";

import { asPartner, openPortal } from "../openPortal";
import {
  businessId,
  otherBusinessId,
  outletId,
  outletRow,
  partnerBusiness,
  partnerOutlet,
} from "../testData";
import type { FoodMemberRole } from "../types";

const businesses = "GET /partner/food/businesses";
const outlets = (id: string) => `GET /partner/food/businesses/${id}/outlets`;
const url = `/partner/food/outlets/${outletId}`;

function open(path: string, routes: Routes) {
  const api = serveApi(routes);
  const user = userEvent.setup();
  return { api, user, ...openPortal(path, asPartner) };
}

const as = (role: FoodMemberRole) =>
  partnerBusiness({ role, contact: role === "owner" ? partnerBusiness().contact : null });

describe("My business", () => {
  const path = "/partner/food/business";

  it("shows an owner the business, the contact data and what is still open", async () => {
    const { api } = open(path, {
      [businesses]: [partnerBusiness()],
      [outlets(businessId)]: [
        outletRow(),
        outletRow({ id: "o2", status: "draft", licenceExpiresOn: null, licenceInReview: true }),
      ],
    });
    expect(await screen.findByRole("heading", { name: "Test Kitchen" })).toBeVisible();
    expect(screen.getByText("Owner")).toBeVisible();
    expect(screen.getByText("+910000000001")).toBeVisible();
    expect(await screen.findByText("1 of 2 outlets, 1 in review")).toBeVisible();
    expect(screen.getByRole("button", { name: "Apply for another business" })).toBeVisible();
    expect(screen.queryByRole("combobox", { name: "Business" })).toBeNull();
    expect(api.unexpected).toEqual([]);
  });

  it.each(["manager", "kitchen_staff"] as const)(
    "shows %s no contact data and no application",
    async (role) => {
      open(path, { [businesses]: [as(role)], [outlets(businessId)]: [] });
      expect(await screen.findByRole("heading", { name: "Test Kitchen" })).toBeVisible();
      expect(await screen.findByText(/no outlet is assigned to you/i)).toBeVisible();
      expect(screen.queryByText("Contact phone")).toBeNull();
      expect(screen.queryByRole("button", { name: /apply/i })).toBeNull();
    },
  );

  it("offers exactly the businesses that the server returned, and switches between them", async () => {
    const second = partnerBusiness({
      id: otherBusinessId,
      displayName: "Green Bowl",
      role: "manager",
      contact: null,
    });
    const { api, user, router } = open(path, {
      [businesses]: [partnerBusiness(), second],
      [outlets(businessId)]: [],
      [outlets(otherBusinessId)]: [],
    });
    await user.click(await screen.findByRole("combobox", { name: "Business" }));
    expect((await screen.findAllByRole("option")).map((option) => option.textContent)).toEqual([
      "Test Kitchen (Owner)",
      "Green Bowl (Manager)",
    ]);
    await user.click(screen.getByRole("option", { name: "Green Bowl (Manager)" }));
    expect(await screen.findByRole("heading", { name: "Green Bowl" })).toBeVisible();
    expect(router.state.location.search).toBe(`?business=${otherBusinessId}`);
    await waitFor(() => expect(api.sent(outlets(otherBusinessId))).toHaveLength(1));
  });

  it.each([path, "/partner/food/outlets"])(
    "never asks for a business outside the own memberships (%s)",
    async (page) => {
      const { api } = open(`${page}?business=${otherBusinessId}`, {
        [businesses]: [partnerBusiness()],
      });
      expect(await screen.findByText("This business is not available to you.")).toBeVisible();
      expect(api.requests.map(({ path: sent }) => sent)).toEqual(["/partner/food/businesses"]);
      expect(screen.queryByRole("button", { name: "New outlet" })).toBeNull();
    },
  );

  it("explains a revoked membership", async () => {
    open(path, { [businesses]: [] });
    expect(await screen.findByText("No access to a food business")).toBeVisible();
  });

  it("shows a rejection with its reason, and lets the owner follow it up", async () => {
    const { api, user } = open(path, {
      [businesses]: [
        partnerBusiness({
          status: "rejected",
          rejection: { reason: "documents_incomplete", rejectedAtUtc: "2026-12-21T08:00:00Z" },
        }),
      ],
      [outlets(businessId)]: [],
      "POST /partner/food/businesses": partnerBusiness({
        id: otherBusinessId,
        status: "pending_approval",
      }),
    });
    expect(await screen.findByText(/Documents incomplete/)).toBeVisible();
    await user.click(screen.getByRole("button", { name: "Apply again" }));
    const form = within(await screen.findByRole("dialog"));
    expect(form.getByLabelText(/display name/i)).toHaveValue("Test Kitchen");
    expect(form.queryByLabelText(/first owner/i)).toBeNull();
    await user.click(form.getByRole("button", { name: "Create application" }));
    await waitFor(() => expect(api.changes()).toHaveLength(1));
    expect(api.changes()[0]!.body).toMatchObject({ previousBusinessId: businessId });
    expect(api.changes()[0]!.body).not.toHaveProperty("ownerUserId");
  });

  it("lets a failed list be loaded again", async () => {
    const { api, user } = open(path, { [businesses]: new Refusal(500) });
    const retry = await screen.findByRole("button", { name: "Try again" });
    api.routes[businesses] = [partnerBusiness()];
    api.routes[outlets(businessId)] = [];
    await user.click(retry);
    expect(await screen.findByRole("heading", { name: "Test Kitchen" })).toBeVisible();
  });
});

describe("My outlets", () => {
  const path = "/partner/food/outlets";

  it.each([
    ["owner", true],
    ["manager", false],
    ["kitchen_staff", false],
  ] as const)("lists the outlets for %s; may create: %s", async (role, mayCreate) => {
    open(path, { [businesses]: [as(role)], [outlets(businessId)]: [outletRow()] });
    expect(await screen.findByRole("link", { name: "Station Road" })).toHaveAttribute("href", url);
    expect(screen.queryByRole("button", { name: "New outlet" }) !== null).toBe(mayCreate);
  });

  it("creates an outlet and opens it", async () => {
    const create = `POST /partner/food/businesses/${businessId}/outlets`;
    const { api, user, router } = open(path, {
      [businesses]: [partnerBusiness()],
      [outlets(businessId)]: [],
      [create]: partnerOutlet({ status: "draft" }),
      [`GET ${url}`]: partnerOutlet({ status: "draft" }),
    });
    await user.click(await screen.findByRole("button", { name: "New outlet" }));
    const form = within(await screen.findByRole("dialog"));
    const fields: [RegExp, string][] = [
      [/^name/i, "Station Road"],
      [/^contact phone/i, "+910000000002"],
      [/^address \*/i, "1 Test Street"],
      [/^city/i, "Pune"],
      [/^state/i, "Maharashtra"],
      [/^postal code/i, "411001"],
    ];
    for (const [label, value] of fields) await user.type(form.getByLabelText(label), value);
    await user.click(form.getByRole("button", { name: "Create outlet" }));
    await waitFor(() => expect(router.state.location.pathname).toBe(url));
    expect(api.sent(create)[0]!.body).toMatchObject({
      kind: "restaurant",
      name: "Station Road",
      description: null,
      country: "IN",
      timeZoneId: "Asia/Kolkata",
    });
  });
});

describe("one outlet of a partner", () => {
  async function openOutlet(role: FoodMemberRole, outlet = partnerOutlet(), over: Routes = {}) {
    const view = open(url, { [businesses]: [as(role)], [`GET ${url}`]: outlet, ...over });
    await screen.findByRole("heading", { level: 1, name: "Station Road" });
    // The role arrives with the list of businesses.
    await screen.findByText("Test Kitchen");
    return view;
  }
  const buttons = () =>
    within(screen.getByRole("main"))
      .queryAllByRole("button")
      .map((button) => button.textContent);

  it.each(["owner", "manager"] as const)("lets %s change contact and settings", async (role) => {
    await openOutlet(role);
    expect(buttons()).toEqual([
      "Pause",
      "Change services",
      "Set PIN codes",
      "Change order terms",
      "Change cash settings",
      "Change hours",
      "Add closure",
      "Change contact",
    ]);
  });

  it("lets kitchen staff only pause", async () => {
    await openOutlet("kitchen_staff");
    expect(buttons()).toEqual(["Pause"]);
  });

  it("shows what the server says about orders, the licence and the last refusal", async () => {
    await openOutlet(
      "owner",
      partnerOutlet(
        {
          status: "draft",
          services: null,
          hours: null,
          orders: {
            isDiscoverable: false,
            takeaway: "licence_missing",
            delivery: "outlet_inactive",
          },
        },
        {
          licence: {
            verified: null,
            inReview: null,
            lastRefusal: {
              reason: "licence_details_mismatch",
              refusedAtUtc: "2026-12-21T08:00:00Z",
            },
          },
        },
      ),
    );
    expect(screen.getByText("No verified FSSAI licence")).toBeVisible();
    expect(screen.getByText("The outlet is not active")).toBeVisible();
    expect(screen.getByText(/Licence details do not match/)).toBeVisible();
    expect(screen.getByText("Services set: open")).toBeVisible();
    expect(screen.queryByRole("button", { name: /accept|refuse|activate|archive/i })).toBeNull();
  });

  it("pauses with the version of the pause, not of the outlet", async () => {
    const { api, user } = await openOutlet("kitchen_staff", partnerOutlet(), {
      [`POST ${url}/pause`]: {},
    });
    await user.click(screen.getByRole("button", { name: "Pause" }));
    await user.click(
      within(await screen.findByRole("dialog")).getByRole("button", { name: "Pause" }),
    );
    expect(await screen.findByRole("status")).toHaveTextContent("The outlet is paused.");
    expect(api.changes()).toEqual([
      expect.objectContaining({ path: `${url}/pause`, ifMatch: '"p1-1"', body: { until: null } }),
    ]);
  });

  it("pauses until a time on the clock of the outlet", async () => {
    const { api, user } = await openOutlet("owner", partnerOutlet(), {
      [`POST ${url}/pause`]: {},
    });
    await user.click(screen.getByRole("button", { name: "Pause" }));
    const form = within(await screen.findByRole("dialog"));
    await user.click(form.getByRole("radio", { name: "Until a certain time" }));
    await user.click(form.getByRole("button", { name: "Pause" }));
    expect(await form.findByText("Enter a date and a time.")).toBeVisible();
    expect(api.changes()).toEqual([]);
    fireEvent.change(form.getByLabelText(/paused until/i), {
      target: { value: "2027-01-15T18:00" },
    });
    await user.click(form.getByRole("button", { name: "Pause" }));
    await waitFor(() =>
      expect(api.changes()[0]?.body).toEqual({ until: "2027-01-15T12:30:00.000Z" }),
    );
  });

  it("resumes a paused outlet", async () => {
    const paused = partnerOutlet({
      pause: {
        isPaused: true,
        pausedAtUtc: "2026-12-27T08:00:00Z",
        pausedUntilUtc: null,
        version: "p1-2",
      },
    });
    const { api, user } = await openOutlet("kitchen_staff", paused, { [`POST ${url}/resume`]: {} });
    expect(screen.getByText("Paused until somebody resumes.")).toBeVisible();
    await user.click(screen.getByRole("button", { name: "Resume" }));
    await user.click(
      within(await screen.findByRole("dialog")).getByRole("button", { name: "Resume" }),
    );
    await waitFor(() =>
      expect(api.changes()).toEqual([
        expect.objectContaining({ path: `${url}/resume`, ifMatch: '"p1-2"' }),
      ]),
    );
  });

  it("saves services, and offers a cloud kitchen no dine-in", async () => {
    const { api, user } = await openOutlet(
      "manager",
      partnerOutlet({
        kind: "cloud_kitchen",
        services: { dineIn: false, takeaway: true, delivery: false },
      }),
      { [`PUT ${url}/services`]: partnerOutlet() },
    );
    await user.click(screen.getByRole("button", { name: "Change services" }));
    const form = within(await screen.findByRole("dialog"));
    expect(form.queryByLabelText("Dine-in")).toBeNull();
    await user.click(form.getByLabelText("Delivery"));
    await user.click(form.getByRole("button", { name: "Save services" }));
    await waitFor(() =>
      expect(api.changes()).toEqual([
        expect.objectContaining({
          ifMatch: '"o1-1"',
          body: { dineIn: false, takeaway: true, delivery: true },
        }),
      ]),
    );
  });

  const delivering = { dineIn: false, takeaway: true, delivery: true };

  it("warns that an outlet without PIN codes delivers nowhere", async () => {
    await openOutlet(
      "kitchen_staff",
      partnerOutlet({
        services: delivering,
        orders: { isDiscoverable: true, takeaway: "accepted", delivery: "accepted" },
      }),
    );
    expect(screen.getByText(/the outlet delivers nowhere until they are set/i)).toBeVisible();
    // The order rules of the server accept delivery, but nobody can get it.
    expect(screen.getByText("No delivery PIN codes")).toBeVisible();
    expect(screen.queryByRole("button", { name: /PIN codes/ })).toBeNull();
  });

  it("does not warn where delivery is not offered, and says that the list is not used", async () => {
    await openOutlet("owner", partnerOutlet({ deliveryPostalCodes: ["411001", "411004"] }));
    expect(screen.getByText("411001, 411004")).toBeVisible();
    expect(screen.getByText("2 PIN codes. Not used while delivery is not offered")).toBeVisible();
    expect(screen.queryByText(/delivers nowhere/i)).toBeNull();
  });

  it("saves the whole list of PIN codes after naming what is wrong and what changes", async () => {
    const outlet = partnerOutlet({
      services: delivering,
      deliveryPostalCodes: ["411001", "411004"],
    });
    const { api, user } = await openOutlet("manager", outlet, {
      [`PUT ${url}/delivery-area`]: outlet,
    });
    await user.click(screen.getByRole("button", { name: "Change PIN codes" }));
    const form = within(await screen.findByRole("dialog"));
    const field = form.getByLabelText("PIN codes");
    expect(field).toHaveValue("411001\n411004");
    fireEvent.change(field, { target: { value: "411004, 41100 560001, 560001" } });
    await user.click(form.getByRole("button", { name: "Save PIN codes" }));
    expect(field).toBeInvalid();
    expect(field).toHaveAccessibleDescription(/^Not a PIN code: 41100\. /);
    expect(api.changes()).toEqual([]);
    fireEvent.change(field, { target: { value: "560001 411004, 560001" } });
    expect(field).toHaveAccessibleDescription("2 of at most 200 PIN codes: 1 added, 1 removed.");
    await user.click(form.getByRole("button", { name: "Save PIN codes" }));
    expect(await screen.findByRole("status")).toHaveTextContent(
      "The delivery PIN codes were saved.",
    );
    expect(api.changes()).toEqual([
      expect.objectContaining({
        path: `${url}/delivery-area`,
        ifMatch: '"o1-1"',
        body: { postalCodes: ["411004", "560001"] },
      }),
    ]);
  });

  it("sends no more than 200 PIN codes, and may send none", async () => {
    const { api, user } = await openOutlet("owner", partnerOutlet({ services: delivering }), {
      [`PUT ${url}/delivery-area`]: new Refusal(400, "delivery_area_too_large"),
    });
    await user.click(screen.getByRole("button", { name: "Set PIN codes" }));
    const form = within(await screen.findByRole("dialog"));
    const many = Array.from({ length: 201 }, (_, index) => String(411001 + index));
    fireEvent.change(form.getByLabelText("PIN codes"), { target: { value: many.join(" ") } });
    await user.click(form.getByRole("button", { name: "Save PIN codes" }));
    expect(form.getByText("Use at most 200 PIN codes. There are 201.")).toBeVisible();
    expect(api.changes()).toEqual([]);
    fireEvent.change(form.getByLabelText("PIN codes"), { target: { value: "" } });
    await user.click(form.getByRole("button", { name: "Save PIN codes" }));
    expect(await form.findByText("An outlet can deliver to at most 200 PIN codes.")).toBeVisible();
    expect(api.changes()[0]!.body).toEqual({ postalCodes: [] });
  });

  it("saves the order terms in whole paise after naming every wrong field", async () => {
    const { api, user } = await openOutlet("manager", partnerOutlet(), {
      [`PUT ${url}/order-terms`]: partnerOutlet({
        orderTerms: {
          minimumOrderMinor: 19_900,
          deliveryFeeMinor: 115,
          collectionInstructions: null,
        },
      }),
    });
    expect(screen.getByText("Free")).toBeVisible();
    await user.click(screen.getByRole("button", { name: "Change order terms" }));
    const form = within(await screen.findByRole("dialog"));
    const minimum = form.getByLabelText("Minimum order for delivery");
    const fee = form.getByLabelText("Delivery fee");
    const instructions = form.getByLabelText("Collection instructions");
    expect(minimum).toHaveValue("");
    fireEvent.change(minimum, { target: { value: "10000.01" } });
    fireEvent.change(fee, { target: { value: "-5" } });
    fireEvent.change(instructions, { target: { value: "x".repeat(301) } });
    await user.click(form.getByRole("button", { name: "Save order terms" }));
    expect(minimum).toHaveAccessibleDescription(/^Enter an amount from ₹0 to ₹10,000, /);
    expect(fee).toHaveAccessibleDescription(/^Enter an amount from ₹0 to ₹1,000, /);
    expect(instructions).toHaveAccessibleDescription("Use at most 300 characters. There are 301.");
    expect(api.changes()).toEqual([]);
    fireEvent.change(minimum, { target: { value: "199" } });
    // 100 * 1.15 is not 115 for a computer.
    fireEvent.change(fee, { target: { value: "1.15" } });
    fireEvent.change(instructions, { target: { value: "  " } });
    await user.click(form.getByRole("button", { name: "Save order terms" }));
    expect(await screen.findByRole("status")).toHaveTextContent("The order terms were saved.");
    expect(api.changes()).toEqual([
      expect.objectContaining({
        path: `${url}/order-terms`,
        ifMatch: '"o1-1"',
        body: { minimumOrderMinor: 19_900, deliveryFeeMinor: 115, collectionInstructions: null },
      }),
    ]);
  });

  it("starts with the saved order terms and shows a refusal of the server", async () => {
    const outlet = partnerOutlet({
      orderTerms: {
        minimumOrderMinor: 0,
        deliveryFeeMinor: 3550,
        collectionInstructions: "Ring at the back door",
      },
    });
    const { api, user } = await openOutlet("owner", outlet, {
      [`PUT ${url}/order-terms`]: new Refusal(400, "delivery_fee_invalid"),
    });
    await user.click(screen.getByRole("button", { name: "Change order terms" }));
    const form = within(await screen.findByRole("dialog"));
    expect(form.getByLabelText("Delivery fee")).toHaveValue("35.50");
    await user.click(form.getByRole("button", { name: "Save order terms" }));
    expect(await form.findByText("The delivery fee must be from ₹0 to ₹1,000.")).toBeVisible();
    expect(api.changes()[0]!.body).toEqual(outlet.outlet.orderTerms);
  });

  it("offers kitchen staff no way to change the order terms", async () => {
    await openOutlet("kitchen_staff", partnerOutlet());
    expect(screen.getByRole("heading", { name: "Order terms" })).toBeVisible();
    expect(screen.queryByRole("button", { name: /order terms/i })).toBeNull();
  });

  it("takes no cash until an owner or manager turns it on, with an amount in whole paise", async () => {
    const { api, user } = await openOutlet("owner", partnerOutlet(), {
      [`PUT ${url}/cash-on-delivery`]: partnerOutlet({
        cashOnDelivery: { enabled: true, maximumMinor: 150_050 },
      }),
    });
    expect(screen.getByText("Not accepted")).toBeVisible();
    expect(screen.getByText("No maximum")).toBeVisible();
    await user.click(screen.getByRole("button", { name: "Change cash settings" }));
    const form = within(await screen.findByRole("dialog"));
    const maximum = form.getByLabelText("Highest order value for cash");
    expect(form.getByRole("checkbox", { name: "Accept cash" })).not.toBeChecked();
    await user.click(form.getByRole("checkbox", { name: "Accept cash" }));
    for (const wrong of ["0", "-1", "50000.01", "abc"]) {
      fireEvent.change(maximum, { target: { value: wrong } });
      await user.click(form.getByRole("button", { name: "Save cash settings" }));
      expect(maximum).toHaveAccessibleDescription(/^Enter an amount above ₹0, up to ₹50,000, /);
    }
    expect(api.changes()).toEqual([]);
    fireEvent.change(maximum, { target: { value: "1500.50" } });
    await user.click(form.getByRole("button", { name: "Save cash settings" }));
    expect(await screen.findByRole("status")).toHaveTextContent("The cash settings were saved.");
    expect(api.changes()).toEqual([
      expect.objectContaining({
        path: `${url}/cash-on-delivery`,
        ifMatch: '"o1-1"',
        body: { enabled: true, maximumMinor: 150_050 },
      }),
    ]);
  });

  it("starts with the saved cash settings and shows a refusal of the server", async () => {
    const outlet = partnerOutlet({ cashOnDelivery: { enabled: true, maximumMinor: 200_000 } });
    const { api, user } = await openOutlet("manager", outlet, {
      [`PUT ${url}/cash-on-delivery`]: new Refusal(400, "cash_maximum_invalid"),
    });
    expect(screen.getByText("₹2,000")).toBeVisible();
    await user.click(screen.getByRole("button", { name: "Change cash settings" }));
    const form = within(await screen.findByRole("dialog"));
    expect(form.getByRole("checkbox", { name: "Accept cash" })).toBeChecked();
    fireEvent.change(form.getByLabelText("Highest order value for cash"), {
      target: { value: "" },
    });
    await user.click(form.getByRole("button", { name: "Save cash settings" }));
    expect(
      await form.findByText("The highest order value for cash must be from ₹0.01 to ₹50,000."),
    ).toBeVisible();
    expect(api.changes()[0]!.body).toEqual({ enabled: true, maximumMinor: null });
  });

  it("offers kitchen staff no way to change the cash settings", async () => {
    await openOutlet("kitchen_staff", partnerOutlet());
    expect(screen.getByRole("heading", { name: "Cash on delivery" })).toBeVisible();
    expect(screen.queryByRole("button", { name: /cash/i })).toBeNull();
  });

  it("saves the whole week of opening hours", async () => {
    const { api, user } = await openOutlet("owner", partnerOutlet(), {
      [`PUT ${url}/hours`]: new Refusal(400, "opening_periods_overlap"),
    });
    await user.click(screen.getByRole("button", { name: "Change hours" }));
    const form = within(await screen.findByRole("dialog"));
    await user.click(form.getByRole("button", { name: "Add a period" }));
    const second = within(form.getByRole("group", { name: "Opening period 2" }));
    fireEvent.change(second.getByLabelText("Opens"), { target: { value: "20:00" } });
    fireEvent.change(second.getByLabelText("Closes"), { target: { value: "23:00" } });
    await user.click(form.getByRole("button", { name: "Save opening hours" }));
    expect(await form.findByText(/two opening periods overlap/i)).toBeVisible();
    expect(api.changes()[0]).toMatchObject({
      ifMatch: '"o1-1"',
      body: {
        periods: [
          { day: "monday", opensAt: "09:00", closesAt: "21:00" },
          { day: "monday", opensAt: "20:00", closesAt: "23:00" },
        ],
      },
    });
  });

  it("adds and cancels a closure", async () => {
    const closure = {
      id: "closure-1",
      startsAtUtc: "2027-01-14T18:30:00Z",
      endsAtUtc: "2027-01-15T18:30:00Z",
      reason: "Festival",
    };
    const { api, user } = await openOutlet("owner", partnerOutlet({ closures: [closure] }), {
      [`POST ${url}/closures`]: partnerOutlet(),
      [`POST ${url}/closures/closure-1/cancel`]: partnerOutlet(),
    });
    await user.click(screen.getByRole("button", { name: "Add closure" }));
    const form = within(await screen.findByRole("dialog"));
    fireEvent.change(form.getByLabelText(/closed from/i), {
      target: { value: "2027-02-01T00:00" },
    });
    fireEvent.change(form.getByLabelText(/open again/i), { target: { value: "2027-01-31T00:00" } });
    await user.click(form.getByRole("button", { name: "Add closure" }));
    expect(await form.findByText("A closure must end after it starts.")).toBeVisible();
    fireEvent.change(form.getByLabelText(/open again/i), { target: { value: "2027-02-02T00:00" } });
    await user.click(form.getByRole("button", { name: "Add closure" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await user.click(screen.getByRole("button", { name: /cancel the closure/i }));
    await user.click(
      within(await screen.findByRole("dialog")).getByRole("button", { name: "Cancel closure" }),
    );
    await waitFor(() => expect(api.changes()).toHaveLength(2));
    expect(api.changes()[0]!.body).toEqual({
      startsAt: "2027-01-31T18:30:00.000Z",
      endsAt: "2027-02-01T18:30:00.000Z",
      reason: null,
    });
    expect(api.changes()[1]!.path).toBe(`${url}/closures/closure-1/cancel`);
  });

  it("tells about a change elsewhere, shows it, and overwrites nothing", async () => {
    const { api, user } = await openOutlet("manager", partnerOutlet());
    api.routes[`PUT ${url}/contact`] = () => {
      const changed = partnerOutlet({}, { version: "o1-2" });
      changed.outlet.profile = { ...changed.outlet.profile, description: "Changed elsewhere" };
      api.routes[`GET ${url}`] = changed;
      return new Refusal(412, "version_mismatch");
    };
    await user.click(screen.getByRole("button", { name: "Change contact" }));
    const form = within(await screen.findByRole("dialog"));
    await user.type(form.getByLabelText(/description/i), "Mine");
    await user.click(form.getByRole("button", { name: "Save changes" }));
    expect(await form.findByText(/somebody else changed this/i)).toBeVisible();
    // The latest data is loaded by now, but the old form still cannot be sent over it.
    expect(form.getByRole("button", { name: "Save changes" })).toBeDisabled();
    await user.click(form.getByRole("button", { name: "Show the latest" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(screen.getByText("Changed elsewhere")).toBeVisible();
    expect(api.changes()).toHaveLength(1);
  });

  it("explains a refusal of the role", async () => {
    const { user } = await openOutlet("owner", partnerOutlet(), {
      [`POST ${url}/pause`]: new Refusal(403, "permission_denied"),
    });
    await user.click(screen.getByRole("button", { name: "Pause" }));
    const form = within(await screen.findByRole("dialog"));
    await user.click(form.getByRole("button", { name: "Pause" }));
    expect(await form.findByText(/your role in this business does not allow this/i)).toBeVisible();
  });

  it("removes the outlet from the screen when the access ends in the middle of the work", async () => {
    const { api, user } = await openOutlet("manager", partnerOutlet());
    api.routes[`POST ${url}/pause`] = () => {
      api.routes[`GET ${url}`] = new Refusal(404, "outlet_not_found");
      api.routes[businesses] = [];
      return new Refusal(404, "outlet_not_found");
    };
    await user.click(screen.getByRole("button", { name: "Pause" }));
    await user.click(
      within(await screen.findByRole("dialog")).getByRole("button", { name: "Pause" }),
    );
    expect(await screen.findByText("Outlet not available")).toBeVisible();
    expect(screen.queryByText("Station Road")).toBeNull();
  });

  it("treats an outlet of somebody else like one that does not exist", async () => {
    open(url, {
      [businesses]: [partnerBusiness()],
      [`GET ${url}`]: new Refusal(404, "outlet_not_found"),
    });
    expect(await screen.findByText("Outlet not available")).toBeVisible();
    expect(screen.getByText("It does not exist, or you have no access to it.")).toBeVisible();
  });
});
