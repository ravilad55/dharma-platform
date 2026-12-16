import { screen, waitFor, within } from "@testing-library/react";
import userEvent, { type UserEvent } from "@testing-library/user-event";

import { accessControlApi } from "@/features/access-control/api";
import { PortalRole } from "@/features/auth/roles";
import { paged, problem } from "@/features/catalog/testData";
import { renderAsSignedIn } from "@/test/render";

import { shopAdminApi } from "./api";
import { ShopsPage } from "./ShopsPage";
import { chooseRowAction } from "./testActions";
import { partnerRow, partnerView, saved } from "./testData";
import type { ShopListItem } from "./types";

vi.mock("./api", () => ({
  shopAdminApi: { list: vi.fn(), get: vi.fn(), activate: vi.fn(), deactivate: vi.fn() },
}));
// The ownership dialog, offered when the owner is refused, searches users.
vi.mock("@/features/access-control/api", () => ({ accessControlApi: { getUsers: vi.fn() } }));

const inactive = partnerRow({ isActive: false });

async function openStatus(user: UserEvent, shop: ShopListItem) {
  vi.mocked(shopAdminApi.list).mockResolvedValue(paged([shop]));
  renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);
  await chooseRowAction(user, shop.name, shop.isActive ? "Deactivate" : "Activate");
  return within(
    screen.getByRole("dialog", {
      name: shop.isActive ? `Deactivate ${shop.name}` : "Activate shop?",
    }),
  );
}

beforeEach(() => {
  for (const call of Object.values(shopAdminApi)) vi.mocked(call).mockReset();
  vi.mocked(accessControlApi.getUsers).mockReset().mockResolvedValue(paged([]));
});

describe("ActivateShopDialog", () => {
  it("activates with the version shown, naming the owner check and the recorded reason", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.activate).mockResolvedValue(saved(partnerView()));
    const dialog = await openStatus(user, inactive);
    expect(
      dialog.getByText(/Asha Patel \(\+91\*{6}3210\), must have an active account/),
    ).toBeInTheDocument();
    expect(
      dialog.getByText(/standard reason “Activated by an administrator” \(admin_activated\)/),
    ).toBeInTheDocument();

    await user.click(dialog.getByRole("button", { name: "Activate" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(shopAdminApi.activate).mock.calls[0]).toEqual([inactive]);
    expect(screen.getByRole("status")).toHaveTextContent("Ganesh Pooja Mart is now active.");
  });

  it("warns in advance when the owner's account is known to be deactivated", async () => {
    const user = userEvent.setup();
    const dialog = await openStatus(user, { ...inactive, ownerIsActive: false });
    expect(dialog.getByText(/so the activation will be refused/)).toBeInTheDocument();
  });

  it("explains an owner who may no longer own the shop (409) and offers to change the owner", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.activate).mockRejectedValue(
      problem(409, "owner_not_eligible", { ownerUserId: ["The owner's account is deactivated."] }),
    );
    const dialog = await openStatus(user, inactive);
    await user.click(dialog.getByRole("button", { name: "Activate" }));

    const refusal = await dialog.findByRole("alert");
    expect(refusal).toHaveTextContent(/need an active account and the Pooja shop owner role/);
    expect(refusal).toHaveTextContent(
      "The owner's account is deactivated. The shop stays inactive.",
    );
    await user.click(within(refusal).getByRole("button", { name: "Change ownership" }));
    expect(
      await screen.findByRole("dialog", { name: "Change ownership of Ganesh Pooja Mart" }),
    ).toBeInTheDocument();
    expect(screen.queryByRole("dialog", { name: "Activate shop?" })).toBeNull();
  });

  it("after a concurrent change (412), reloads and stops when the shop is already active", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.activate).mockRejectedValue(problem(412, "version_mismatch"));
    vi.mocked(shopAdminApi.get).mockResolvedValue(partnerView({ version: "v1-101" }));
    const dialog = await openStatus(user, inactive);
    await user.click(dialog.getByRole("button", { name: "Activate" }));

    await user.click(
      within(await dialog.findByRole("alert")).getByRole("button", { name: "Reload" }),
    );
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(shopAdminApi.get).toHaveBeenCalledWith(inactive.id, expect.anything());
    expect(screen.getByRole("status")).toHaveTextContent("Ganesh Pooja Mart is already active.");
    expect(shopAdminApi.activate).toHaveBeenCalledOnce();
  });

  it("does not blame another administrator when the version did not reach the server (428)", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.activate).mockRejectedValue(problem(428, "precondition_required"));
    const dialog = await openStatus(user, inactive);
    await user.click(dialog.getByRole("button", { name: "Activate" }));

    expect(await dialog.findByRole("alert")).toHaveTextContent(
      "This item could not be updated safely. Refresh and try again.",
    );
    expect(dialog.queryByRole("button", { name: "Reload" })).toBeNull();
  });
});

describe("DeactivateShopDialog", () => {
  it("requires a reason, shows the consequences and sends the explanation", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.deactivate).mockResolvedValue(saved(partnerView({ isActive: false })));
    const dialog = await openStatus(user, partnerRow());
    const consequences = dialog.getByRole("note");
    expect(consequences).toHaveTextContent("customers cannot see its products");
    expect(consequences).toHaveTextContent("its 42 products, its carts and its orders are kept");

    await user.click(dialog.getByRole("button", { name: "Deactivate shop" }));
    expect(await dialog.findByText("Choose a reason.")).toBeInTheDocument();
    expect(shopAdminApi.deactivate).not.toHaveBeenCalled();

    await user.click(dialog.getByRole("combobox", { name: /Reason/ }));
    expect(screen.getAllByRole("option").map((option) => option.textContent)).toEqual([
      "Verification pending",
      "Policy violation",
      "Quality issue",
      "Requested by the owner",
      "Temporarily closed",
      "Other",
    ]);
    await user.click(screen.getByRole("option", { name: "Temporarily closed" }));
    await user.type(dialog.getByLabelText(/Explanation/), "Renovation until 2027-01-15");
    expect(dialog.getByText(/27 of 500 characters/)).toBeInTheDocument();
    await user.click(dialog.getByRole("button", { name: "Deactivate shop" }));

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(shopAdminApi.deactivate).mock.calls[0]).toEqual([
      partnerRow(),
      { reason: "temporarily_closed", explanation: "Renovation until 2027-01-15" },
    ]);
    expect(screen.getByRole("status")).toHaveTextContent("Ganesh Pooja Mart is now inactive.");
  });

  it("shows the server's explanation rule (400), then tries again on the reloaded version (412)", async () => {
    const user = userEvent.setup();
    const rule =
      "Leave out phone numbers and email addresses: the explanation is kept in the audit trail.";
    vi.mocked(shopAdminApi.deactivate)
      .mockRejectedValueOnce(problem(400, "shop_invalid", { explanation: [rule] }))
      .mockRejectedValueOnce(problem(412, "version_mismatch"))
      .mockResolvedValueOnce(saved(partnerView({ isActive: false })));
    vi.mocked(shopAdminApi.get).mockResolvedValue(partnerView({ version: "v1-101" }));
    const dialog = await openStatus(user, partnerRow());
    await user.click(dialog.getByRole("combobox", { name: /Reason/ }));
    await user.click(screen.getByRole("option", { name: "Other" }));
    await user.type(dialog.getByLabelText(/Explanation/), "Call 98765 43210");
    await user.click(dialog.getByRole("button", { name: "Deactivate shop" }));
    expect(await dialog.findByText(rule)).toBeInTheDocument();

    await user.clear(dialog.getByLabelText(/Explanation/));
    await user.click(dialog.getByRole("button", { name: "Deactivate shop" }));
    const conflict = await dialog.findByText(/Another administrator changed this shop/);
    await user.click(within(conflict.closest<HTMLElement>('[role="alert"]')!).getByRole("button"));
    await waitFor(() => expect(dialog.queryByRole("alert")).toBeNull());

    // The reason chosen before the reload is kept: it is the administrator's, not the shop's.
    await user.click(dialog.getByRole("button", { name: "Deactivate shop" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(shopAdminApi.deactivate).mock.calls[2]).toEqual([
      expect.objectContaining({ version: "v1-101" }),
      { reason: "other", explanation: null },
    ]);
  });

  it("does not blame another administrator when the version did not reach the server (428)", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.deactivate).mockRejectedValue(problem(428, "precondition_required"));
    const dialog = await openStatus(user, partnerRow());
    await user.click(dialog.getByRole("combobox", { name: /Reason/ }));
    await user.click(screen.getByRole("option", { name: "Quality issue" }));
    await user.click(dialog.getByRole("button", { name: "Deactivate shop" }));

    expect(await dialog.findByRole("alert")).toHaveTextContent(
      "This item could not be updated safely. Refresh and try again.",
    );
    expect(dialog.queryByRole("button", { name: "Reload" })).toBeNull();
    expect(dialog.getByRole("combobox", { name: /Reason/ })).toHaveTextContent("Quality issue");
  });
});
