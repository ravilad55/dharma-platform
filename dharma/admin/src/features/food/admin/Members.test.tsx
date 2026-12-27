import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { Refusal, type Routes, serveApi } from "@/test/fakeApi";

import { asAdmin, openPortal } from "../openPortal";
import {
  account,
  adminBusiness,
  businessId,
  member,
  outletId,
  outletRow,
  page,
  secondOutletId,
  staffUserId,
} from "../testData";

const url = `/admin/food/businesses/${businessId}`;
const manager = member({
  id: "member-2",
  userId: staffUserId,
  role: "manager",
  outletIds: [outletId],
  version: "m1-2",
});

async function openMembers(over: Routes = {}) {
  const api = serveApi({
    [`GET ${url}`]: adminBusiness({ status: "approved" }),
    [`GET ${url}/members`]: [member(), manager],
    [`GET ${url}/outlets`]: [
      outletRow(),
      outletRow({ id: secondOutletId, name: "Market Yard" }),
      outletRow({ id: "archived", name: "Closed one", isArchived: true }),
    ],
    "GET /admin/users": page([
      account(),
      account({ id: staffUserId, displayName: "Manu Manager", maskedPhone: "+91******0002" }),
    ]),
    ...over,
  });
  const user = userEvent.setup();
  openPortal(`/food/businesses/${businessId}`, asAdmin);
  await screen.findByRole("row", { name: /Olivia Owner/ });
  return {
    api,
    user,
    /** Opens an action of a member and answers with the dialog. */
    act: async (name: string, action: string) => {
      await user.click(screen.getByRole("button", { name: `Actions for ${name}` }));
      await user.click(await screen.findByRole("menuitem", { name: action }));
      return within(await screen.findByRole("dialog"));
    },
  };
}

describe("members of a food business", () => {
  it("shows who they are, their role, state and outlets", async () => {
    await openMembers({
      [`GET ${url}/members`]: [
        member(),
        manager,
        member({
          id: "member-3",
          userId: "unknown-account",
          role: "kitchen_staff",
          isActive: false,
        }),
      ],
    });
    const rows = within(screen.getByRole("table", { name: "Members" }))
      .getAllByRole("row")
      .slice(1);
    expect(rows[0]).toHaveTextContent(/Olivia Owner.*Owner.*Active.*Can sign in.*All outlets/);
    expect(rows[1]).toHaveTextContent(/Manu Manager.*Manager.*Active.*Station Road/);
    // The API gives no name for this account: its id is shown, and nothing invented.
    expect(rows[2]).toHaveTextContent(/Account unknown-account.*Kitchen staff.*Revoked/);
  });

  it("adds an existing account with a role and outlets, but offers no archived outlet", async () => {
    const { api, user } = await openMembers({ [`POST ${url}/members`]: manager });
    await user.click(screen.getByRole("button", { name: "Add member" }));
    const form = within(await screen.findByRole("dialog"));
    await user.click(form.getByRole("button", { name: "Add member" }));
    expect(await form.findByText("Choose an account.")).toBeVisible();
    expect(api.changes()).toEqual([]);
    await user.click(form.getByRole("combobox", { name: /account/i }));
    await user.click(await screen.findByRole("option", { name: /Manu Manager/ }));
    expect(form.queryByLabelText(/Closed one/)).toBeNull();
    await user.click(form.getByLabelText(/Market Yard/));
    await user.click(form.getByRole("button", { name: "Add member" }));
    await waitFor(() =>
      expect(api.changes()).toEqual([
        expect.objectContaining({
          path: `${url}/members`,
          body: { userId: staffUserId, role: "manager", outletIds: [secondOutletId] },
        }),
      ]),
    );
  });

  it("changes a role with the version of the member", async () => {
    const path = `${url}/members/member-2/role`;
    const { api, user, act } = await openMembers({ [`PUT ${path}`]: manager });
    const form = await act("Manu Manager", "Change role");
    expect(form.getByRole("button", { name: "Change role" })).toBeDisabled();
    await user.click(form.getByRole("combobox", { name: /role/i }));
    await user.click(await screen.findByRole("option", { name: "Kitchen staff" }));
    await user.click(form.getByRole("button", { name: "Change role" }));
    await waitFor(() =>
      expect(api.changes()).toEqual([
        expect.objectContaining({ path, ifMatch: '"m1-2"', body: { role: "kitchen_staff" } }),
      ]),
    );
  });

  it("assigns outlets", async () => {
    const path = `${url}/members/member-2/outlets`;
    const { api, user, act } = await openMembers({ [`PUT ${path}`]: manager });
    const form = await act("Manu Manager", "Assign outlets");
    expect(form.getByLabelText(/Station Road/)).toBeChecked();
    await user.click(form.getByLabelText(/Station Road/));
    await user.click(form.getByLabelText(/Market Yard/));
    await user.click(form.getByRole("button", { name: "Save outlets" }));
    await waitFor(() =>
      expect(api.changes()).toEqual([
        expect.objectContaining({ path, ifMatch: '"m1-2"', body: { outletIds: [secondOutletId] } }),
      ]),
    );
  });

  it("offers outlets created meanwhile, and never drops an assignment that it does not know", async () => {
    const path = `${url}/members/member-2/outlets`;
    const { api, user, act } = await openMembers({
      [`GET ${url}/members`]: [
        member(),
        { ...manager, outletIds: [outletId, "archived", "not-in-the-list"] },
      ],
      [`PUT ${path}`]: manager,
    });
    api.routes[`GET ${url}/outlets`] = [outletRow(), outletRow({ id: "new", name: "Brand New" })];
    const form = await act("Manu Manager", "Assign outlets");
    await user.click(await form.findByLabelText(/Brand New/));
    await user.click(form.getByRole("button", { name: "Save outlets" }));
    await waitFor(() =>
      expect(api.changes()[0]?.body).toEqual({ outletIds: [outletId, "not-in-the-list", "new"] }),
    );
  });

  it("explains that the last owner cannot be revoked", async () => {
    const path = `${url}/members/member-1/revoke`;
    const { api, user, act } = await openMembers({
      [`POST ${path}`]: new Refusal(409, "last_owner"),
    });
    const form = await act("Olivia Owner", "Revoke access");
    expect(api.changes()).toEqual([]);
    await user.click(form.getByRole("button", { name: "Revoke access" }));
    expect(await form.findByText(/this is the last owner/i)).toBeVisible();
    expect(form.getByRole("button", { name: "Revoke access" })).toBeEnabled();
  });

  it("transfers the ownership only after both choices were made", async () => {
    const path = `${url}/members/member-1/transfer-ownership`;
    const { api, user, act } = await openMembers({ [`POST ${path}`]: manager });
    const form = await act("Olivia Owner", "Transfer ownership");
    const submit = form.getByRole("button", { name: "Transfer ownership" });
    await user.click(form.getByRole("combobox", { name: /new owner/i }));
    await user.click(await screen.findByRole("option", { name: "Manu Manager" }));
    expect(submit).toBeDisabled();
    await user.click(form.getByRole("combobox", { name: /what happens/i }));
    await user.click(await screen.findByRole("option", { name: "Becomes a manager" }));
    await user.click(submit);
    await waitFor(() =>
      expect(api.changes()).toEqual([
        expect.objectContaining({
          path,
          ifMatch: '"m1-1"',
          body: { toMembershipId: "member-2", previousOwner: "manager" },
        }),
      ]),
    );
  });

  it("offers a revoked member only the return", async () => {
    const path = `${url}/members/member-2/restore`;
    const { api, user } = await openMembers({
      [`GET ${url}/members`]: [member(), { ...manager, isActive: false, outletIds: [] }],
      [`POST ${path}`]: manager,
    });
    await user.click(screen.getByRole("button", { name: "Actions for Manu Manager" }));
    expect((await screen.findAllByRole("menuitem")).map((item) => item.textContent)).toEqual([
      "Restore",
    ]);
    await user.click(screen.getByRole("menuitem", { name: "Restore" }));
    await user.click(
      within(await screen.findByRole("dialog")).getByRole("button", { name: "Restore" }),
    );
    await waitFor(() =>
      expect(api.changes()).toEqual([expect.objectContaining({ path, ifMatch: '"m1-2"' })]),
    );
  });
});
