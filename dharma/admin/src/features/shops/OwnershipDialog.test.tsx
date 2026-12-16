import { screen, waitFor, within } from "@testing-library/react";
import userEvent, { type UserEvent } from "@testing-library/user-event";

import { accessControlApi } from "@/features/access-control/api";
import { PortalRole } from "@/features/auth/roles";
import { paged, problem } from "@/features/catalog/testData";
import { renderAsSignedIn } from "@/test/render";

import { shopAdminApi } from "./api";
import { ShopsPage } from "./ShopsPage";
import { chooseRowAction } from "./testActions";
import { dharmaRow, partnerRow, partnerView, saved, shopOwner } from "./testData";
import type { ShopListItem } from "./types";

vi.mock("./api", () => ({
  shopAdminApi: { list: vi.fn(), get: vi.fn(), changeOwnership: vi.fn() },
}));
vi.mock("@/features/access-control/api", () => ({ accessControlApi: { getUsers: vi.fn() } }));

const asha = shopOwner({ id: "owner-1", displayName: "Asha Patel", maskedPhone: "+91******3210" });
const ravi = shopOwner();

async function openOwnership(user: UserEvent, shop: ShopListItem) {
  vi.mocked(shopAdminApi.list).mockResolvedValue(paged([shop]));
  renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);
  await chooseRowAction(user, shop.name, "Change ownership");
  return within(screen.getByRole("dialog", { name: `Change ownership of ${shop.name}` }));
}

type Dialog = Awaited<ReturnType<typeof openOwnership>>;

async function choose(user: UserEvent, dialog: Dialog, owner: RegExp) {
  await user.click(dialog.getByRole("combobox", { name: /New owner/ }));
  await user.click(await screen.findByRole("option", { name: owner }));
}

describe("OwnershipDialog", () => {
  beforeEach(() => {
    for (const call of Object.values(shopAdminApi)) vi.mocked(call).mockReset();
    vi.mocked(accessControlApi.getUsers)
      .mockReset()
      .mockResolvedValue(paged([asha, ravi]));
  });

  it("transfers a partner shop to another owner, explaining what stays", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.changeOwnership).mockResolvedValue(
      saved(partnerView({ ownerUserId: ravi.id })),
    );
    const dialog = await openOwnership(user, partnerRow());
    const warning = dialog.getByRole("note");
    expect(warning).toHaveTextContent(
      "Asha Patel (+91******3210) will stop managing this shop, and the new owner will manage it",
    );
    expect(warning).toHaveTextContent(
      "Its 42 products, and its carts and orders, stay with the shop.",
    );
    expect(warning).toHaveTextContent("The shop stays active.");

    await user.click(dialog.getByRole("button", { name: "Transfer shop" }));
    expect(await dialog.findByText("Choose the new owner.")).toBeInTheDocument();
    expect(shopAdminApi.changeOwnership).not.toHaveBeenCalled();

    await user.click(dialog.getByRole("combobox", { name: /New owner/ }));
    const current = await screen.findByRole("option", { name: /Asha Patel/ });
    expect(current).toHaveTextContent("owns this shop now");
    expect(current).toHaveAttribute("aria-disabled", "true");
    await user.click(screen.getByRole("option", { name: /Ravi Kumar/ }));
    expect(warning).toHaveTextContent("and Ravi Kumar (+91******1234) will manage it");

    await user.click(dialog.getByRole("button", { name: "Transfer shop" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(shopAdminApi.changeOwnership).mock.calls[0]).toEqual([
      partnerRow(),
      { operatedBy: "partner", ownerUserId: "owner-2" },
    ]);
    expect(screen.getByRole("status")).toHaveTextContent(
      "Ganesh Pooja Mart was transferred to Ravi Kumar (+91******1234).",
    );
    expect(shopAdminApi.list).toHaveBeenCalledTimes(2);
  });

  it("converts a partner shop to a Dharma shop without an owner", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.changeOwnership).mockResolvedValue(
      saved(partnerView({ operatedBy: "dharma", ownerUserId: null })),
    );
    const dialog = await openOwnership(user, partnerRow());
    await user.click(dialog.getByRole("radio", { name: /Convert to a Dharma shop/ }));
    expect(dialog.queryByRole("combobox")).toBeNull();
    expect(dialog.getByRole("note")).toHaveTextContent("Dharma administrators will run it.");

    await user.click(dialog.getByRole("button", { name: "Convert to Dharma shop" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(shopAdminApi.changeOwnership).mock.calls[0]?.[1]).toEqual({
      operatedBy: "dharma",
      ownerUserId: null,
    });
    expect(screen.getByRole("status")).toHaveTextContent("Ganesh Pooja Mart is now run by Dharma.");
  });

  it("converts a Dharma shop to a partner shop, which needs an owner", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.changeOwnership).mockResolvedValue(
      saved(partnerView({ ...dharmaRow(), operatedBy: "partner", ownerUserId: ravi.id })),
    );
    const dialog = await openOwnership(user, dharmaRow());
    expect(dialog.queryByRole("radio")).toBeNull();
    expect(dialog.getByRole("note")).toHaveTextContent("The shop stays inactive.");

    await user.click(dialog.getByRole("button", { name: "Convert to partner shop" }));
    expect(await dialog.findByText("Choose the new owner.")).toBeInTheDocument();
    await choose(user, dialog, /Ravi Kumar/);
    await user.click(dialog.getByRole("button", { name: "Convert to partner shop" }));

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(shopAdminApi.changeOwnership).mock.calls[0]).toEqual([
      dharmaRow(),
      { operatedBy: "partner", ownerUserId: "owner-2" },
    ]);
    expect(screen.getByRole("status")).toHaveTextContent(
      "Dharma Samagri Store is now a partner shop owned by Ravi Kumar (+91******1234).",
    );
  });

  it("shows why the server refused the owner (409), then recovers from a concurrent change (412)", async () => {
    const user = userEvent.setup();
    const theirs = partnerView({
      ownerUserId: "owner-9",
      ownerDisplayName: "Kiran Shah",
      ownerMaskedPhone: "+91******7777",
      version: "v1-102",
    });
    vi.mocked(shopAdminApi.get).mockResolvedValue(theirs);
    vi.mocked(shopAdminApi.changeOwnership)
      .mockRejectedValueOnce(
        problem(409, "owner_not_eligible", {
          ownerUserId: ["This user does not have the POOJA_SHOP role. Grant it first."],
        }),
      )
      .mockRejectedValueOnce(problem(412, "version_mismatch"))
      .mockResolvedValueOnce(saved(partnerView({ ownerUserId: ravi.id })));
    const dialog = await openOwnership(user, partnerRow());
    await choose(user, dialog, /Ravi Kumar/);
    await user.click(dialog.getByRole("button", { name: "Transfer shop" }));
    expect(
      await dialog.findByText("This user does not have the POOJA_SHOP role. Grant it first.", {
        selector: "p",
      }),
    ).toBeInTheDocument();

    await user.click(dialog.getByRole("button", { name: "Transfer shop" }));
    const conflict = await dialog.findByText(/Another administrator changed this shop/);
    await user.click(within(conflict.closest<HTMLElement>('[role="alert"]')!).getByRole("button"));
    expect(
      await dialog.findByText("Now: partner shop owned by Kiran Shah (+91******7777)."),
    ).toBeInTheDocument();
    expect(dialog.getByRole("combobox", { name: /New owner/ })).toHaveValue("");

    await choose(user, dialog, /Ravi Kumar/);
    await user.click(dialog.getByRole("button", { name: "Transfer shop" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(shopAdminApi.changeOwnership).mock.calls[2]?.[0]).toMatchObject({
      version: "v1-102",
    });
  });

  it("does not blame another administrator when the version did not reach the server (428)", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.changeOwnership).mockRejectedValue(
      problem(428, "precondition_required"),
    );
    const dialog = await openOwnership(user, partnerRow());
    await choose(user, dialog, /Ravi Kumar/);
    await user.click(dialog.getByRole("button", { name: "Transfer shop" }));

    expect(await dialog.findByRole("alert")).toHaveTextContent(
      "This item could not be updated safely. Refresh and try again.",
    );
    expect(dialog.queryByRole("button", { name: "Reload" })).toBeNull();
    expect(dialog.getByRole("combobox", { name: /New owner/ })).toHaveValue(
      "Ravi Kumar (+91******1234)",
    );
  });
});
