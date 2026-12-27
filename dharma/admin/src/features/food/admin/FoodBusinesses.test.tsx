import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { noAnswer, Refusal, type Routes, serveApi } from "@/test/fakeApi";

import { asAdmin, openPortal } from "../openPortal";
import {
  account,
  adminBusiness,
  businessId,
  listItem,
  otherBusinessId,
  outletId,
  outletRow,
  ownerUserId,
  page,
} from "../testData";

const list = "GET /admin/food/businesses";
const create = "POST /admin/food/businesses";
const one = `GET /admin/food/businesses/${businessId}`;
const url = `/admin/food/businesses/${businessId}`;

function serve(over: Routes = {}) {
  return serveApi({
    [list]: page([listItem()]),
    "GET /admin/food/businesses/without-owner": [],
    "GET /admin/users": page([account()]),
    [one]: adminBusiness(),
    [`GET ${url}/members`]: [],
    [`GET ${url}/outlets`]: [],
    ...over,
  });
}

const dialog = () => screen.findByRole("dialog");

describe("list of food businesses", () => {
  it("shows a skeleton first, then the businesses, with rejected and archived ones apart", async () => {
    serve({
      [list]: page([
        listItem({ status: "rejected", rejectionReason: "documents_incomplete" }),
        listItem({
          id: otherBusinessId,
          displayName: "Old Kitchen",
          status: "suspended",
          isArchived: true,
        }),
      ]),
    });
    openPortal("/food/businesses", asAdmin);
    expect(await screen.findByRole("status", { name: "Loading food businesses" })).toBeVisible();
    const rejected = await screen.findByRole("row", { name: /^Test Kitchen/ });
    expect(rejected).toHaveTextContent("Rejected");
    expect(rejected).toHaveTextContent("Documents incomplete");
    expect(rejected).not.toHaveTextContent("Archived");
    const archived = screen.getByRole("row", { name: /Old Kitchen/ });
    expect(archived).toHaveTextContent("Suspended");
    expect(archived).toHaveTextContent("Archived");
    expect(archived).not.toHaveTextContent("Rejected");
  });

  it("sends only the filters that the API has, and starts again on the first page", async () => {
    const api = serve({ [list]: page([listItem()], 45) });
    const user = userEvent.setup();
    openPortal("/food/businesses", asAdmin);
    await user.click(await screen.findByRole("button", { name: /next page/i }));
    await waitFor(() => expect(api.sent(list).at(-1)?.params).toMatchObject({ page: 2 }));
    await user.click(screen.getByRole("combobox", { name: "Status" }));
    await user.click(await screen.findByRole("option", { name: "Suspended" }));
    await waitFor(() =>
      expect(api.sent(list).at(-1)?.params).toEqual({
        status: "suspended",
        archived: false,
        page: 1,
        pageSize: 20,
      }),
    );
    await user.click(screen.getByRole("switch", { name: "Show archived ones" }));
    await waitFor(() => expect(api.sent(list).at(-1)?.params).toMatchObject({ archived: true }));
  });

  it("finds by name when the page holds every result", async () => {
    const api = serve({
      [list]: page([listItem(), listItem({ id: otherBusinessId, displayName: "Green Bowl" })]),
    });
    const user = userEvent.setup();
    openPortal("/food/businesses", asAdmin);
    await screen.findByText("Green Bowl");
    await user.type(screen.getByLabelText("Find by name"), "green");
    expect(screen.queryByText("Test Kitchen")).toBeNull();
    expect(screen.getByText("Green Bowl")).toBeVisible();
    expect(api.sent(list)).toHaveLength(1);
  });

  it("offers no search by name while there are more results than shown", async () => {
    serve({ [list]: page([listItem()], 45) });
    openPortal("/food/businesses", asAdmin);
    await screen.findByText("Test Kitchen");
    expect(screen.getByLabelText("Find by name")).toBeDisabled();
    expect(screen.getByText(/available when all results fit on one page/i)).toBeVisible();
  });

  it("says when there is nothing, and lets a failure be tried again", async () => {
    const api = serve({ [list]: new Refusal(503) });
    const user = userEvent.setup();
    openPortal("/food/businesses", asAdmin);
    const alert = await screen.findByRole("alert");
    api.routes[list] = page([]);
    await user.click(within(alert).getByRole("button", { name: "Try again" }));
    expect(await screen.findByText("No food businesses found")).toBeVisible();
  });

  it("points at businesses without an owner who can sign in", async () => {
    serve({
      "GET /admin/food/businesses/without-owner": [{ businessId, code: "business_without_owner" }],
    });
    openPortal("/food/businesses", asAdmin);
    const note = await screen.findByText(/no owner who can sign in/i);
    expect(
      await within(note.parentElement!).findByRole("link", { name: "Test Kitchen" }),
    ).toHaveAttribute("href", `/food/businesses/${businessId}`);
  });
});

describe("new application", () => {
  async function openForm(over: Routes = {}) {
    const api = serve(over);
    const user = userEvent.setup();
    const { router } = openPortal("/food/businesses", asAdmin);
    await user.click(await screen.findByRole("button", { name: "New application" }));
    const form = within(await dialog());
    return { api, user, router, form };
  }

  async function fill({ user, form }: Awaited<ReturnType<typeof openForm>>) {
    await user.click(form.getByRole("combobox", { name: /first owner/i }));
    await user.click(await screen.findByRole("option", { name: /Olivia Owner/ }));
    await user.type(form.getByLabelText(/legal name/i), "Test Kitchen Private Limited");
    await user.type(form.getByLabelText(/display name/i), "Test Kitchen");
    await user.type(form.getByLabelText(/contact phone/i), "+91 00000 00001");
  }

  it("asks for an existing account and valid fields before it sends anything", async () => {
    const { api, user, form } = await openForm();
    await user.click(form.getByRole("button", { name: "Create application" }));
    expect(await form.findByText("Choose the account of the first owner.")).toBeVisible();
    expect(form.getByText("Legal name is required.")).toBeVisible();
    expect(api.changes()).toEqual([]);
    // Every account can be found, not only holders of a portal role.
    expect(api.sent("GET /admin/users").every(({ params }) => params.role === undefined)).toBe(
      true,
    );
  });

  it("sends the application once, for the chosen account, and opens the business", async () => {
    let answer: (value: unknown) => void = () => {};
    const open = await openForm({
      [create]: () => new Promise((resolve) => (answer = resolve)),
    });
    await fill(open);
    const submit = open.form.getByRole("button", { name: "Create application" });
    await open.user.click(submit);
    await waitFor(() => expect(submit).toBeDisabled());
    answer(adminBusiness());
    await waitFor(() =>
      expect(open.router.state.location.pathname).toBe(`/food/businesses/${businessId}`),
    );
    expect(open.api.changes()).toEqual([
      expect.objectContaining({
        path: "/admin/food/businesses",
        body: {
          legalName: "Test Kitchen Private Limited",
          displayName: "Test Kitchen",
          contactPhone: "+910000000001",
          contactEmail: null,
          gstin: null,
          previousBusinessId: null,
          ownerUserId,
        },
      }),
    ]);
  });

  it("puts the field messages of the server on the fields", async () => {
    const open = await openForm({
      [create]: new Refusal(400, "food_request_invalid", {
        errors: { gstin: ["This value is invalid."] },
      }),
    });
    await fill(open);
    await open.user.click(open.form.getByRole("button", { name: "Create application" }));
    expect(await open.form.findByText("This value is invalid.")).toBeVisible();
    expect(open.form.getByLabelText(/gstin/i)).toHaveAttribute("aria-invalid", "true");
  });

  it("does not offer to send again when no answer arrived, because it may exist already", async () => {
    const open = await openForm({ [create]: noAnswer });
    await fill(open);
    await open.user.click(open.form.getByRole("button", { name: "Create application" }));
    expect(await open.form.findByText(/may have been saved already/i)).toBeVisible();
    expect(open.form.getByRole("button", { name: "Create application" })).toBeDisabled();
  });

  it("explains a deactivated account in its own words", async () => {
    const open = await openForm({ [create]: new Refusal(409, "user_inactive") });
    await fill(open);
    await open.user.click(open.form.getByRole("button", { name: "Create application" }));
    expect(await open.form.findByText(/account is deactivated. Choose an active/i)).toBeVisible();
  });
});

describe("decisions on a food business", () => {
  async function openBusiness(over: Routes = {}) {
    const api = serve(over);
    const user = userEvent.setup();
    const view = openPortal(`/food/businesses/${businessId}`, asAdmin);
    await screen.findByRole("heading", { level: 1, name: "Test Kitchen" });
    return { api, user, ...view };
  }
  const actions = ["Approve", "Reject", "Suspend", "Reinstate", "Archive", "New application"];
  const offered = () => actions.filter((name) => screen.queryByRole("button", { name }) !== null);

  it.each([
    ["pending_approval", ["Approve", "Reject", "Archive"]],
    ["approved", ["Suspend"]],
    ["suspended", ["Reinstate", "Archive"]],
    ["rejected", ["Archive", "New application"]],
  ] as const)("offers for %s only what can follow", async (status, expected) => {
    await openBusiness({ [one]: adminBusiness({ status }) });
    expect(offered()).toEqual(expected);
  });

  it("offers nothing for an archived business and tells rejection and archive apart", async () => {
    await openBusiness({
      [one]: adminBusiness({
        status: "rejected",
        rejection: {
          reason: "other",
          note: "Internal text",
          rejectedAtUtc: "2026-12-21T08:00:00Z",
          rejectedByUserId: "admin-1",
        },
        archive: {
          reason: "rejected",
          note: null,
          archivedAtUtc: "2026-12-22T08:00:00Z",
          archivedByUserId: "admin-1",
        },
      }),
    });
    expect(offered()).toEqual([]);
    expect(screen.queryByRole("button", { name: "Add member" })).toBeNull();
    expect(screen.getByText("Rejected: Other")).toBeVisible();
    expect(screen.getByText("Internal text")).toBeVisible();
    expect(screen.getByText("Archived: Application rejected")).toBeVisible();
  });

  it.each([
    ["Approve", "pending_approval", "approve"],
    ["Suspend", "approved", "suspend"],
    ["Reinstate", "suspended", "reinstate"],
  ] as const)(
    "asks before %s, sends the version and shows the new status",
    async (label, status, action) => {
      const { api, user } = await openBusiness({ [one]: adminBusiness({ status }) });
      const after = adminBusiness({
        status: action === "suspend" ? "suspended" : "approved",
        version: "b1-2",
      });
      api.routes[`POST ${url}/${action}`] = () => {
        api.routes[one] = after;
        return after;
      };
      await user.click(screen.getByRole("button", { name: label }));
      expect(api.changes()).toEqual([]);
      await user.click(within(await dialog()).getByRole("button", { name: label }));
      expect(await screen.findByRole("status")).toHaveTextContent(/Test Kitchen is/);
      expect(api.changes()).toEqual([
        expect.objectContaining({ path: `${url}/${action}`, ifMatch: '"b1-1"' }),
      ]);
      expect(
        await screen.findByText(action === "suspend" ? "Suspended" : "Approved"),
      ).toBeInTheDocument();
    },
  );

  it("rejects with a reason of the API, and wants a note for Other", async () => {
    const { api, user } = await openBusiness();
    api.routes[`POST ${url}/reject`] = adminBusiness({ status: "rejected" });
    await user.click(screen.getByRole("button", { name: "Reject" }));
    const form = within(await dialog());
    await user.click(form.getByRole("button", { name: "Reject" }));
    expect(await form.findByText("Choose a reason.")).toBeVisible();
    await user.click(form.getByRole("combobox", { name: /reason/i }));
    await user.click(await screen.findByRole("option", { name: "Other" }));
    await user.click(form.getByRole("button", { name: "Reject" }));
    expect(await form.findByText('The reason "Other" needs a note.')).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.type(form.getByLabelText(/internal note/i), "Test note");
    await user.click(form.getByRole("button", { name: "Reject" }));
    await waitFor(() =>
      expect(api.changes()).toEqual([
        expect.objectContaining({
          path: `${url}/reject`,
          ifMatch: '"b1-1"',
          body: { reason: "other", note: "Test note" },
        }),
      ]),
    );
  });

  it("never sends again by itself after somebody else was faster", async () => {
    const { api, user } = await openBusiness();
    api.routes[`POST ${url}/approve`] = () => {
      api.routes[one] = adminBusiness({ status: "rejected", version: "b1-2" });
      return new Refusal(412, "version_mismatch");
    };
    await user.click(screen.getByRole("button", { name: "Approve" }));
    const form = within(await dialog());
    await user.click(form.getByRole("button", { name: "Approve" }));
    expect(await form.findByText(/somebody else changed this/i)).toBeVisible();
    expect(form.getByRole("button", { name: "Approve" })).toBeDisabled();
    await user.click(form.getByRole("button", { name: "Show the latest" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(screen.getByRole("button", { name: "New application" })).toBeVisible();
    expect(api.changes()).toHaveLength(1);
  });

  it("explains why an approval was refused", async () => {
    const { user } = await openBusiness({
      [`POST ${url}/approve`]: new Refusal(409, "business_owner_required"),
    });
    await user.click(screen.getByRole("button", { name: "Approve" }));
    const form = within(await dialog());
    await user.click(form.getByRole("button", { name: "Approve" }));
    expect(await form.findByText(/needs an owner with an active account/i)).toBeVisible();
  });

  it("corrects names and contact with their own versions", async () => {
    const { api, user } = await openBusiness({
      [`PUT ${url}/names`]: {},
      [`PUT ${url}/profile`]: adminBusiness(),
    });
    await user.click(screen.getByRole("button", { name: "Correct names" }));
    let form = within(await dialog());
    await user.type(form.getByLabelText(/display name/i), " Two");
    await user.click(form.getByRole("button", { name: "Save names" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await user.click(screen.getByRole("button", { name: "Correct contact" }));
    form = within(await dialog());
    await user.type(form.getByLabelText(/contact email/i), "test@example.invalid");
    await user.click(form.getByRole("button", { name: "Save changes" }));
    await waitFor(() => expect(api.changes()).toHaveLength(2));
    expect(api.changes()).toEqual([
      expect.objectContaining({
        ifMatch: '"g1-7"',
        body: { legalName: "Test Kitchen Private Limited", displayName: "Test Kitchen Two" },
      }),
      expect.objectContaining({
        ifMatch: '"b1-1"',
        body: { contactPhone: "+910000000001", contactEmail: "test@example.invalid", gstin: null },
      }),
    ]);
  });

  it("lists the outlets with their licence and leads to them", async () => {
    await openBusiness({
      [`GET ${url}/outlets`]: [outletRow({ licenceExpiresOn: null, licenceInReview: true })],
    });
    const row = await screen.findByRole("row", { name: /Station Road/ });
    expect(row).toHaveTextContent("Not verified, one in review");
    expect(within(row).getByRole("link")).toHaveAttribute(
      "href",
      `/food/businesses/${businessId}/outlets/${outletId}`,
    );
  });

  it("says when a business does not exist", async () => {
    serve({ [one]: new Refusal(404, "business_not_found") });
    openPortal(`/food/businesses/${businessId}`, asAdmin);
    expect(await screen.findByText("Business not found")).toBeVisible();
  });
});
