import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { AxiosError, AxiosHeaders, type AxiosResponse } from "axios";

import { PortalRole } from "@/features/auth/roles";
import { renderAsSignedIn } from "@/test/render";

import { AccessControlPage } from "./AccessControlPage";
import { accessControlApi } from "./api";
import type { AdminUser } from "./types";

vi.mock("./api", () => ({ accessControlApi: { getUsers: vi.fn(), changeRole: vi.fn() } }));

const self: AdminUser = {
  id: "user-1",
  displayName: "Asha Admin",
  maskedPhone: "+91******0001",
  isActive: true,
  roles: ["CUSTOMER", "ADMIN"],
  createdAtUtc: "2026-01-02T00:00:00Z",
  version: "r1-aaaa",
};
const shopOwner: AdminUser = {
  id: "user-2",
  displayName: "Ravi Shop",
  maskedPhone: "+91******0002",
  isActive: true,
  roles: ["CUSTOMER", "POOJA_SHOP"],
  createdAtUtc: "2026-02-03T00:00:00Z",
  version: "r1-bbbb",
};
const inactive: AdminUser = {
  id: "user-3",
  displayName: "Old Account",
  maskedPhone: "+91******0003",
  isActive: false,
  roles: ["CUSTOMER"],
  createdAtUtc: "2026-03-04T00:00:00Z",
  version: "r1-cccc",
};

function page(items: AdminUser[]) {
  return { items, page: 1, pageSize: 20, totalCount: items.length };
}

function problem(status: number, code: string) {
  const config = { headers: new AxiosHeaders() };
  const response = { status, data: { code }, headers: {}, config, statusText: "" } as AxiosResponse;
  return new AxiosError("Request failed", "ERR_BAD_REQUEST", config, {}, response);
}

function rowOf(name: string) {
  return screen.getByRole("cell", { name: new RegExp(name) }).closest("tr")!;
}

describe("AccessControlPage", () => {
  beforeEach(() => {
    vi.mocked(accessControlApi.getUsers).mockReset();
    vi.mocked(accessControlApi.changeRole).mockReset();
  });

  it("lists users with masked phones, roles and status", async () => {
    vi.mocked(accessControlApi.getUsers).mockResolvedValue(page([self, shopOwner, inactive]));
    renderAsSignedIn(<AccessControlPage />, [PortalRole.Admin]);

    expect(screen.getByRole("status", { name: "Loading users" })).toBeInTheDocument();
    expect(await screen.findByRole("cell", { name: "Asha Admin (you)" })).toBeInTheDocument();
    const shopRow = rowOf("Ravi Shop");
    expect(within(shopRow).getByText("+91******0002")).toBeInTheDocument();
    expect(within(shopRow).getByText("Pooja shop owner")).toBeInTheDocument();
    expect(within(rowOf("Old Account")).getByText("Inactive")).toBeInTheDocument();
    expect(accessControlApi.getUsers).toHaveBeenCalledWith(
      { page: 1, pageSize: 20, sort: "-createdAt" },
      expect.anything(),
    );
  });

  it("sends validated filters and server sort to the API", async () => {
    const user = userEvent.setup();
    vi.mocked(accessControlApi.getUsers).mockResolvedValue(page([shopOwner]));
    renderAsSignedIn(<AccessControlPage />, [PortalRole.Admin]);
    await screen.findByRole("cell", { name: "Ravi Shop" });

    await user.type(screen.getByLabelText(/Search by name/), "x".repeat(101));
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    expect(await screen.findByText("Use 100 characters or fewer.")).toBeInTheDocument();

    await user.clear(screen.getByLabelText(/Search by name/));
    await user.type(screen.getByLabelText(/Search by name/), "Ravi");
    await user.click(screen.getByRole("combobox", { name: "Role" }));
    await user.click(screen.getByRole("option", { name: "Pooja shop owner" }));
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    await waitFor(() =>
      expect(accessControlApi.getUsers).toHaveBeenLastCalledWith(
        { page: 1, pageSize: 20, sort: "-createdAt", search: "Ravi", role: "POOJA_SHOP" },
        expect.anything(),
      ),
    );

    await user.click(screen.getByRole("button", { name: /^Name/ }));
    await waitFor(() =>
      expect(accessControlApi.getUsers).toHaveBeenLastCalledWith(
        expect.objectContaining({ sort: "name", page: 1 }),
        expect.anything(),
      ),
    );
  });

  it("grants a role after confirmation, using the row's version, and refreshes", async () => {
    const user = userEvent.setup();
    vi.mocked(accessControlApi.getUsers).mockResolvedValue(page([self, shopOwner]));
    vi.mocked(accessControlApi.changeRole).mockResolvedValue({
      ...shopOwner,
      roles: [...shopOwner.roles, "ADMIN"],
      version: "r1-new",
    });
    renderAsSignedIn(<AccessControlPage />, [PortalRole.Admin]);
    await screen.findByRole("cell", { name: "Ravi Shop" });

    await user.click(
      screen.getByRole("button", { name: "Grant Platform administrator for Ravi Shop" }),
    );
    const dialog = screen.getByRole("dialog", { name: "Grant role?" });
    expect(dialog).toHaveTextContent("Grant Platform administrator to Ravi Shop?");
    expect(accessControlApi.changeRole).not.toHaveBeenCalled();

    await user.click(within(dialog).getByRole("button", { name: "Grant role" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(accessControlApi.changeRole).mock.calls[0]?.[0]).toEqual({
      user: shopOwner,
      roleCode: "ADMIN",
      action: "assign",
    });
    await waitFor(() => expect(accessControlApi.getUsers).toHaveBeenCalledTimes(2));
  });

  it("removes a role, and cancelling does nothing", async () => {
    const user = userEvent.setup();
    vi.mocked(accessControlApi.getUsers).mockResolvedValue(page([shopOwner]));
    vi.mocked(accessControlApi.changeRole).mockResolvedValue({
      ...shopOwner,
      roles: ["CUSTOMER"],
    });
    renderAsSignedIn(<AccessControlPage />, [PortalRole.Admin]);
    const remove = await screen.findByRole("button", {
      name: "Remove Pooja shop owner for Ravi Shop",
    });

    await user.click(remove);
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(accessControlApi.changeRole).not.toHaveBeenCalled();

    await user.click(remove);
    await user.click(screen.getByRole("button", { name: "Remove role" }));
    await waitFor(() => expect(accessControlApi.changeRole).toHaveBeenCalledOnce());
    expect(vi.mocked(accessControlApi.changeRole).mock.calls[0]?.[0]).toMatchObject({
      roleCode: "POOJA_SHOP",
      action: "remove",
    });
  });

  it("does not offer self-grants or grants to inactive accounts", async () => {
    vi.mocked(accessControlApi.getUsers).mockResolvedValue(page([self, inactive]));
    renderAsSignedIn(<AccessControlPage />, [PortalRole.Admin]);
    await screen.findByRole("cell", { name: "Asha Admin (you)" });

    expect(
      screen.getByRole("button", { name: "Grant Pooja shop owner for Asha Admin" }),
    ).toBeDisabled();
    expect(screen.getAllByLabelText("You cannot grant roles to yourself.")).not.toHaveLength(0);
    // Self-removal stays possible; the server protects the last active administrator.
    expect(
      screen.getByRole("button", { name: "Remove Platform administrator for Asha Admin" }),
    ).toBeEnabled();
    expect(
      screen.getByRole("button", { name: "Grant Platform administrator for Old Account" }),
    ).toBeDisabled();
  });

  it("explains a conflict without closing the dialog and refreshes the list", async () => {
    const user = userEvent.setup();
    vi.mocked(accessControlApi.getUsers).mockResolvedValue(page([self]));
    vi.mocked(accessControlApi.changeRole).mockRejectedValue(problem(409, "last_admin"));
    renderAsSignedIn(<AccessControlPage />, [PortalRole.Admin]);

    await user.click(
      await screen.findByRole("button", { name: "Remove Platform administrator for Asha Admin" }),
    );
    const dialog = screen.getByRole("dialog", { name: "Remove role?" });
    expect(dialog).toHaveTextContent("You will lose this access immediately.");
    await user.click(within(dialog).getByRole("button", { name: "Remove role" }));

    expect(await within(dialog).findByRole("alert")).toHaveTextContent(
      "At least one active administrator must remain.",
    );
    await waitFor(() => expect(accessControlApi.getUsers).toHaveBeenCalledTimes(2));
  });

  it("reports a stale version (412) as a concurrent change", async () => {
    const user = userEvent.setup();
    vi.mocked(accessControlApi.getUsers).mockResolvedValue(page([shopOwner]));
    vi.mocked(accessControlApi.changeRole).mockRejectedValue(problem(412, "version_mismatch"));
    renderAsSignedIn(<AccessControlPage />, [PortalRole.Admin]);

    await user.click(
      await screen.findByRole("button", { name: "Remove Pooja shop owner for Ravi Shop" }),
    );
    await user.click(screen.getByRole("button", { name: "Remove role" }));
    expect(await screen.findByRole("alert")).toHaveTextContent(/changed by someone else/);
  });

  it("shows the empty state and a retryable error", async () => {
    const user = userEvent.setup();
    vi.mocked(accessControlApi.getUsers)
      .mockRejectedValueOnce(problem(403, "forbidden"))
      .mockResolvedValueOnce(page([]));
    renderAsSignedIn(<AccessControlPage />, [PortalRole.Admin]);

    expect(await screen.findByRole("alert")).toHaveTextContent(
      "You do not have permission to perform this action.",
    );
    await user.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByText("No users found")).toBeInTheDocument();
  });

  it.each([
    ["Content approver", "CONTENT_APPROVER"],
    ["Booking contact data", "BOOKING_CONTACT"],
  ])("offers the additional right %s only for an administrator", async (label, code) => {
    const colleague: AdminUser = { ...self, id: "user-9", displayName: "Chitra Colleague" };
    vi.mocked(accessControlApi.getUsers).mockResolvedValue(page([colleague, shopOwner]));
    const user = userEvent.setup();
    renderAsSignedIn(<AccessControlPage />, [PortalRole.Admin]);
    await screen.findByRole("cell", { name: "Chitra Colleague" });
    expect(screen.getByRole("button", { name: `Grant ${label} for Ravi Shop` })).toBeDisabled();
    await user.click(screen.getByRole("button", { name: `Grant ${label} for Chitra Colleague` }));
    vi.mocked(accessControlApi.changeRole).mockResolvedValue(colleague);
    await user.click(await screen.findByRole("button", { name: "Grant role" }));
    await waitFor(() => expect(accessControlApi.changeRole).toHaveBeenCalledTimes(1));
    expect(vi.mocked(accessControlApi.changeRole).mock.calls[0]![0]).toMatchObject({
      user: { id: "user-9" },
      roleCode: code,
      action: "assign",
    });
  });
});
