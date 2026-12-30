import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { Refusal, type Routes, serveApi } from "@/test/fakeApi";

import { asAdmin, openPortal } from "../openPortal";
import {
  adminBusiness,
  adminOutlet,
  businessId,
  otherBusinessId,
  outletId,
  page,
} from "../testData";
import type { AdminFoodOutlet } from "../types";

const url = `/admin/food/outlets/${outletId}`;
const submitted: AdminFoodOutlet["licence"] = {
  verified: null,
  submitted: {
    number: "10000000000009",
    expiresOn: "2027-12-31",
    submittedAtUtc: "2026-12-22T08:00:00Z",
    submittedByUserId: "admin-1",
  },
  lastRefusal: null,
};

async function openOutlet(outlet: AdminFoodOutlet, over: Routes = {}) {
  const api = serveApi({
    [`GET ${url}`]: outlet,
    [`GET /admin/food/businesses/${businessId}`]: adminBusiness({ status: "approved" }),
    "GET /admin/users": page([]),
    ...over,
  });
  const user = userEvent.setup();
  openPortal(`/food/businesses/${businessId}/outlets/${outletId}`, asAdmin);
  await screen.findByRole("heading", { level: 1, name: "Station Road" });
  return {
    api,
    user,
    open: async (name: string) => {
      await user.click(screen.getByRole("button", { name }));
      return within(await screen.findByRole("dialog"));
    },
  };
}

describe("an outlet for administrators", () => {
  it("activates through the server and shows what the server finds missing", async () => {
    const { api, user, open } = await openOutlet(adminOutlet({ status: "draft" }), {
      [`POST ${url}/activate`]: new Refusal(409, "licence_missing"),
    });
    // Offered although something is missing: the portal does not decide.
    const form = await open("Activate");
    await user.click(form.getByRole("button", { name: "Activate" }));
    expect(await form.findByText(/no verified FSSAI licence/i)).toBeVisible();
    expect(api.changes()).toEqual([expect.objectContaining({ ifMatch: '"o1-1"' })]);
  });

  it("offers an active outlet only the deactivation, and archives only others", async () => {
    await openOutlet(adminOutlet());
    expect(screen.getByRole("button", { name: "Deactivate" })).toBeVisible();
    expect(screen.queryByRole("button", { name: "Archive" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Activate" })).toBeNull();
  });

  it("says why an outlet with open orders is not archived, and keeps the dialog open", async () => {
    const { api, user, open } = await openOutlet(adminOutlet({ status: "deactivated" }), {
      [`POST ${url}/archive`]: new Refusal(409, "outlet_has_open_orders"),
    });
    const form = await open("Archive");
    expect(form.getByText(/All its food orders must have ended first/)).toBeVisible();
    await user.click(form.getByRole("combobox", { name: /reason/i }));
    await user.click(await screen.findByRole("option", { name: "Business closed" }));
    await user.click(form.getByRole("button", { name: "Archive" }));
    expect(await form.findByText(/still has food orders that have not ended/)).toBeVisible();
    expect(api.changes()).toHaveLength(1);
    expect(screen.queryByText(/was archived/)).toBeNull();
  });

  it("changes nothing on an archived outlet", async () => {
    await openOutlet(
      adminOutlet(
        { status: "deactivated" },
        {
          archive: {
            reason: "business_closed",
            note: "Internal text",
            archivedAtUtc: "2026-12-22T08:00:00Z",
            archivedByUserId: "admin-1",
          },
        },
      ),
    );
    expect(screen.getByText("Archived: Business closed")).toBeVisible();
    for (const name of [/activate/i, /pause/i, /licence/i, /hours/i, /services/i, /correct/i]) {
      expect(screen.queryByRole("button", { name })).toBeNull();
    }
  });

  it("shows the delivery PIN codes, but offers no way to change them", async () => {
    await openOutlet(
      adminOutlet({
        services: { dineIn: false, takeaway: true, delivery: true },
        deliveryPostalCodes: ["411001", "411004"],
      }),
    );
    expect(screen.getByRole("heading", { name: "Delivery PIN codes" })).toBeVisible();
    expect(screen.getByText("411001, 411004")).toBeVisible();
    expect(screen.getByText("2 PIN codes")).toBeVisible();
    expect(screen.getByRole("button", { name: "Change services" })).toBeVisible();
    expect(screen.queryByRole("button", { name: /PIN codes/ })).toBeNull();
  });

  it("shows the order terms, but offers no way to change them", async () => {
    await openOutlet(
      adminOutlet({
        orderTerms: {
          minimumOrderMinor: 19_900,
          deliveryFeeMinor: 3550,
          collectionInstructions: "Ring at the back door",
        },
      }),
    );
    expect(screen.getByRole("heading", { name: "Order terms" })).toBeVisible();
    for (const text of ["₹199", "₹35.50", "Ring at the back door"]) {
      expect(screen.getByText(text)).toBeVisible();
    }
    expect(screen.queryByRole("button", { name: /order terms/i })).toBeNull();
  });

  it("shows the cash settings, but offers no way to change them", async () => {
    await openOutlet(adminOutlet({ cashOnDelivery: { enabled: true, maximumMinor: 150_000 } }));
    expect(screen.getByRole("heading", { name: "Cash on delivery" })).toBeVisible();
    expect(screen.getByText("Accepted")).toBeVisible();
    expect(screen.getByText("₹1,500")).toBeVisible();
    expect(screen.queryByRole("button", { name: /cash/i })).toBeNull();
  });

  it("does not show an outlet under another business", async () => {
    serveApi({
      [`GET ${url}`]: adminOutlet(),
      [`GET /admin/food/businesses/${otherBusinessId}`]: adminBusiness({ id: otherBusinessId }),
    });
    openPortal(`/food/businesses/${otherBusinessId}/outlets/${outletId}`, asAdmin);
    expect(await screen.findByText("Outlet not found")).toBeVisible();
    expect(screen.queryByText("Station Road")).toBeNull();
  });

  it("submits a licence with 14 digits and its last valid day", async () => {
    const { api, user, open } = await openOutlet(
      adminOutlet({}, { licence: { verified: null, submitted: null, lastRefusal: null } }),
      { [`POST ${url}/licence/submit`]: adminOutlet({}, { licence: submitted }) },
    );
    expect(screen.queryByRole("button", { name: "Accept" })).toBeNull();
    const form = await open("Submit a licence");
    await user.type(form.getByLabelText(/licence number/i), "123");
    await user.click(form.getByRole("button", { name: "Submit licence" }));
    expect(await form.findByText("An FSSAI licence number has 14 digits.")).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.type(form.getByLabelText(/licence number/i), "00000000009");
    fireEvent.change(form.getByLabelText(/last valid day/i), { target: { value: "2027-12-31" } });
    await user.click(form.getByRole("button", { name: "Submit licence" }));
    await waitFor(() =>
      expect(api.changes()).toEqual([
        expect.objectContaining({
          ifMatch: '"o1-1"',
          body: { number: "12300000000009", expiresOn: "2027-12-31" },
        }),
      ]),
    );
  });

  it("accepts a submitted licence after a question", async () => {
    const { api, user, open } = await openOutlet(adminOutlet({}, { licence: submitted }), {
      [`POST ${url}/licence/accept`]: adminOutlet(),
    });
    const form = await open("Accept");
    expect(form.getByText(/10000000000009/)).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.click(form.getByRole("button", { name: "Accept licence" }));
    await waitFor(() => expect(api.changes()).toHaveLength(1));
    expect(api.changes()[0]).toMatchObject({
      path: `${url}/licence/accept`,
      ifMatch: '"o1-1"',
    });
  });

  it("refuses a licence with one of the four reasons", async () => {
    const { api, user, open } = await openOutlet(adminOutlet({}, { licence: submitted }), {
      [`POST ${url}/licence/refuse`]: adminOutlet(),
    });
    const form = await open("Refuse");
    expect(form.getByRole("button", { name: "Refuse licence" })).toBeDisabled();
    await user.click(form.getByRole("combobox", { name: /reason/i }));
    expect((await screen.findAllByRole("option")).map((option) => option.textContent)).toEqual([
      "Licence not found",
      "Licence details do not match",
      "Licence not in force",
      "Licence expired",
    ]);
    await user.click(screen.getByRole("option", { name: "Licence not in force" }));
    await user.click(form.getByRole("button", { name: "Refuse licence" }));
    await waitFor(() =>
      expect(api.changes()).toEqual([
        expect.objectContaining({ body: { reason: "licence_not_in_force" } }),
      ]),
    );
  });

  it("corrects the whole profile, but never the kind", async () => {
    const { api, user, open } = await openOutlet(adminOutlet(), { [`PUT ${url}`]: adminOutlet() });
    const form = await open("Correct profile");
    expect(form.getByRole("combobox", { name: /kind/i })).toHaveAttribute("aria-disabled", "true");
    await user.clear(form.getByLabelText(/^city/i));
    await user.type(form.getByLabelText(/^city/i), "Nashik");
    await user.click(form.getByRole("button", { name: "Save changes" }));
    await waitFor(() =>
      expect(api.changes()).toEqual([
        expect.objectContaining({
          path: url,
          ifMatch: '"o1-1"',
        }),
      ]),
    );
    expect(api.changes()[0]!.body).toMatchObject({
      city: "Nashik",
      name: "Station Road",
      latitude: null,
    });
  });
});
