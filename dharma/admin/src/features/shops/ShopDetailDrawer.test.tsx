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

vi.mock("./api", () => ({
  shopAdminApi: { list: vi.fn(), get: vi.fn(), deactivate: vi.fn() },
}));
// The ownership dialog searches users.
vi.mock("@/features/access-control/api", () => ({ accessControlApi: { getUsers: vi.fn() } }));

async function openDetails(user: UserEvent) {
  renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);
  await user.click(await screen.findByRole("button", { name: "Ganesh Pooja Mart" }));
}

const drawer = () => within(screen.getByRole("dialog", { name: "Ganesh Pooja Mart" }));

describe("ShopDetailDrawer", () => {
  beforeEach(() => {
    for (const call of Object.values(shopAdminApi)) vi.mocked(call).mockReset();
    vi.mocked(shopAdminApi.list).mockResolvedValue(paged([partnerRow()]));
    vi.mocked(shopAdminApi.get).mockResolvedValue(partnerView());
    vi.mocked(accessControlApi.getUsers).mockReset().mockResolvedValue(paged([]));
  });

  it("shows the shop, its owner with a masked phone, its products and the actions", async () => {
    const user = userEvent.setup();
    await openDetails(user);
    await screen.findByRole("dialog", { name: "Ganesh Pooja Mart" });

    const details = drawer();
    for (const text of [
      "Partner",
      "Pooja samagri since 1990",
      "Thane",
      "+91 22 2534 0000", // the shop's own number, which administrators edit
      "orders@example.com",
      "Asha Patel",
      "42 (in any state)",
    ]) {
      expect(details.getByText(text)).toBeInTheDocument();
    }
    expect(details.getByText("Phone (masked)").nextSibling).toHaveTextContent("+91******3210");
    expect(details.getByRole("button", { name: "Edit profile" })).toBeEnabled();
    expect(details.getByRole("button", { name: "Change ownership" })).toBeEnabled();
    expect(details.getByRole("button", { name: "Deactivate" })).toBeEnabled();
    expect(details.getByRole("link", { name: "View products" })).toHaveAttribute(
      "href",
      `/catalog/products?shopId=${partnerRow().id}`,
    );
    expect(shopAdminApi.get).toHaveBeenCalledWith(partnerRow().id, expect.anything());

    await user.click(details.getByRole("button", { name: "Close shop details" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("also opens from the row's menu, and gives focus back when it closes", async () => {
    const user = userEvent.setup();
    renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);
    await chooseRowAction(user, "Ganesh Pooja Mart", "View details");
    expect(await screen.findByRole("dialog", { name: "Ganesh Pooja Mart" })).toBeInTheDocument();

    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(screen.getByRole("button", { name: "Actions for Ganesh Pooja Mart" })).toHaveFocus();
  });

  it("says a Dharma shop has no owner", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.get).mockResolvedValue(
      partnerView({
        operatedBy: "dharma",
        ownerUserId: null,
        ownerDisplayName: null,
        ownerMaskedPhone: null,
        ownerIsActive: null,
      }),
    );
    await openDetails(user);
    expect(
      await screen.findByText("Run by Dharma administrators, without an owner."),
    ).toBeInTheDocument();
  });

  it("runs an action on the loaded version, then shows the fresh shop and the result", async () => {
    const user = userEvent.setup();
    const latest = partnerView({ version: "v1-101" });
    vi.mocked(shopAdminApi.get)
      .mockResolvedValueOnce(latest)
      .mockResolvedValue(partnerView({ isActive: false, version: "v1-102" }));
    vi.mocked(shopAdminApi.deactivate).mockResolvedValue(saved(partnerView({ isActive: false })));
    await openDetails(user);
    await user.click(await screen.findByRole("button", { name: "Deactivate" }));

    const dialog = within(screen.getByRole("dialog", { name: "Deactivate Ganesh Pooja Mart" }));
    await user.click(dialog.getByRole("combobox", { name: /Reason/ }));
    await user.click(screen.getByRole("option", { name: "Quality issue" }));
    await user.click(dialog.getByRole("button", { name: "Deactivate shop" }));

    await waitFor(() =>
      expect(drawer().getByRole("status")).toHaveTextContent("Ganesh Pooja Mart is now inactive."),
    );
    expect(drawer().getByRole("button", { name: "Activate" })).toBeInTheDocument();
    expect(vi.mocked(shopAdminApi.deactivate).mock.calls[0]?.[0]).toEqual(latest);
  });

  it("leaves the page usable after a dialog was opened over the drawer", async () => {
    const user = userEvent.setup();
    await openDetails(user);
    for (const [action, title] of [
      ["Edit profile", "Edit Ganesh Pooja Mart"],
      ["Change ownership", "Change ownership of Ganesh Pooja Mart"],
      ["Deactivate", "Deactivate Ganesh Pooja Mart"],
    ] as const) {
      await user.click(await drawer().findByRole("button", { name: action }));
      const dialog = within(screen.getByRole("dialog", { name: title }));
      await user.click(dialog.getByRole("button", { name: "Cancel" }));
      // Hidden layers count too: a leftover one keeps the page behind it unreachable for good.
      await waitFor(() => expect(screen.getAllByRole("dialog", { hidden: true })).toHaveLength(1));
    }

    await user.click(drawer().getByRole("button", { name: "Close shop details" }));
    await waitFor(() => expect(screen.queryByRole("dialog", { hidden: true })).toBeNull());
    expect(screen.getByRole("heading", { name: "Shops" })).toBeInTheDocument();
  });

  it("offers a retry when the shop cannot be loaded", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.get)
      .mockRejectedValueOnce(problem(404, "shop_not_found"))
      .mockResolvedValue(partnerView());
    await openDetails(user);
    expect(await screen.findByText("Could not load this shop")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("dialog", { name: "Ganesh Pooja Mart" })).toBeInTheDocument();
  });
});
