import { screen, waitFor, within } from "@testing-library/react";
import userEvent, { type UserEvent } from "@testing-library/user-event";

import { PortalRole } from "@/features/auth/roles";
import { paged, problem } from "@/features/catalog/testData";
import { renderAsSignedIn } from "@/test/render";

import { shopAdminApi } from "./api";
import { ShopsPage } from "./ShopsPage";
import { chooseRowAction } from "./testActions";
import { partnerRow, partnerView, saved } from "./testData";
import type { ShopView } from "./types";

vi.mock("./api", () => ({
  shopAdminApi: { list: vi.fn(), get: vi.fn(), update: vi.fn() },
}));

async function openEdit(user: UserEvent) {
  renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);
  await chooseRowAction(user, "Ganesh Pooja Mart", "Edit profile");
  return within(screen.getByRole("dialog", { name: "Edit Ganesh Pooja Mart" }));
}

const name = /Shop name/;

describe("EditShopDialog", () => {
  beforeEach(() => {
    for (const call of Object.values(shopAdminApi)) vi.mocked(call).mockReset();
    vi.mocked(shopAdminApi.list).mockResolvedValue(paged([partnerRow()]));
    vi.mocked(shopAdminApi.get).mockResolvedValue(partnerView());
  });

  it("loads the shop, then saves the profile with the version it loaded", async () => {
    const user = userEvent.setup();
    let answer!: (shop: ShopView) => void;
    vi.mocked(shopAdminApi.get).mockReturnValueOnce(
      new Promise((resolve) => {
        answer = resolve;
      }),
    );
    vi.mocked(shopAdminApi.update).mockResolvedValue(saved(partnerView({ name: "Ganesh Mart" })));
    const form = await openEdit(user);

    expect(form.getByRole("status", { name: "Loading shop details" })).toBeInTheDocument();
    expect(form.getByRole("button", { name: "Save changes" })).toBeDisabled();
    expect(form.getByRole("button", { name: "Cancel" })).toBeEnabled();
    answer(partnerView());
    expect(await form.findByLabelText(name)).toHaveValue("Ganesh Pooja Mart");
    expect(form.getByLabelText("Shop contact phone")).toHaveValue("+91 22 2534 0000");
    expect(form.getByLabelText("Shop contact email")).toHaveValue("orders@example.com");
    expect(
      form.getByText(/Partner shop owned by Asha Patel \(\+91\*{6}3210\)/),
    ).toBeInTheDocument();

    await user.clear(form.getByLabelText(name));
    await user.type(form.getByLabelText(name), "Ganesh Mart");
    await user.clear(form.getByLabelText("City"));
    await user.click(form.getByRole("button", { name: "Save changes" }));

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(shopAdminApi.update).mock.calls[0]).toEqual([
      partnerView(),
      {
        name: "Ganesh Mart",
        description: "Pooja samagri since 1990",
        contactPhone: "+91 22 2534 0000",
        contactEmail: "orders@example.com",
        city: null,
      },
    ]);
    expect(screen.getByRole("status")).toHaveTextContent("Ganesh Mart was saved.");
    expect(shopAdminApi.list).toHaveBeenCalledTimes(2);
  });

  it("explains a change by another administrator (412) and reloads their version", async () => {
    const user = userEvent.setup();
    const theirs = partnerView({ city: "Mumbai", version: "v1-101" });
    vi.mocked(shopAdminApi.get).mockResolvedValueOnce(partnerView()).mockResolvedValue(theirs);
    vi.mocked(shopAdminApi.update)
      .mockRejectedValueOnce(problem(412, "version_mismatch"))
      .mockResolvedValueOnce(saved(theirs));
    const form = await openEdit(user);
    await form.findByLabelText(name);

    await user.clear(form.getByLabelText("City"));
    await user.type(form.getByLabelText("City"), "Pune");
    await user.click(form.getByRole("button", { name: "Save changes" }));

    const conflict = await form.findByRole("alert");
    expect(conflict).toHaveTextContent(/Another administrator changed this shop/);
    expect(conflict).toHaveTextContent(/your change was not saved/);
    expect(form.getByLabelText("City")).toHaveValue("Pune"); // nothing typed is lost before reloading

    await user.click(within(conflict).getByRole("button", { name: "Reload" }));
    await waitFor(() => expect(form.getByLabelText("City")).toHaveValue("Mumbai"));
    expect(form.queryByRole("alert")).toBeNull();

    await user.click(form.getByRole("button", { name: "Save changes" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(shopAdminApi.update).mock.calls[1]?.[0]).toMatchObject({ version: "v1-101" });
  });

  it("does not blame another administrator when the version did not reach the server (428)", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.update).mockRejectedValue(problem(428, "precondition_required"));
    const form = await openEdit(user);
    await form.findByLabelText(name);
    await user.click(form.getByRole("button", { name: "Save changes" }));

    const refusal = await form.findByRole("alert");
    expect(refusal).toHaveTextContent("This item could not be updated safely.");
    expect(refusal).not.toHaveTextContent("Another administrator");
    expect(form.getByRole("button", { name: "Save changes" })).toBeEnabled();
  });

  it("shows the server's field messages (400)", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.update).mockRejectedValue(
      problem(400, "shop_invalid", { contactEmail: ["Enter a valid email address (server)."] }),
    );
    const form = await openEdit(user);
    await form.findByLabelText(name);
    await user.click(form.getByRole("button", { name: "Save changes" }));
    expect(
      await form.findByText("Enter a valid email address (server).", { selector: "p" }),
    ).toBeInTheDocument();
    expect(form.getByRole("alert")).toHaveTextContent("Please check the highlighted fields");
  });

  it("offers a retry when the shop cannot be loaded (404), without letting anything be saved", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.get)
      .mockRejectedValueOnce(problem(404, "shop_not_found"))
      .mockResolvedValue(partnerView());
    const form = await openEdit(user);

    expect(await form.findByText("Could not load this shop")).toBeInTheDocument();
    expect(form.getByRole("button", { name: "Save changes" })).toBeDisabled();
    await user.click(form.getByRole("button", { name: "Try again" }));
    expect(await form.findByLabelText(name)).toHaveValue("Ganesh Pooja Mart");
    expect(form.getByRole("button", { name: "Save changes" })).toBeEnabled();
  });
});
