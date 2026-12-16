import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent, { type UserEvent } from "@testing-library/user-event";

import { accessControlApi } from "@/features/access-control/api";
import { PortalRole } from "@/features/auth/roles";
import { paged, problem } from "@/features/catalog/testData";
import { renderAsSignedIn } from "@/test/render";

import { shopAdminApi } from "./api";
import { ShopsPage } from "./ShopsPage";
import { partnerView, saved, shopOwner } from "./testData";

vi.mock("./api", () => ({
  shopAdminApi: { list: vi.fn(), get: vi.fn(), create: vi.fn() },
}));
vi.mock("@/features/access-control/api", () => ({ accessControlApi: { getUsers: vi.fn() } }));

const ravi = shopOwner();
const deactivated = shopOwner({
  id: "owner-3",
  displayName: "Meena Iyer",
  maskedPhone: "+91******5678",
  isActive: false,
});

async function openForm(user: UserEvent) {
  renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);
  await screen.findByText("No shops found");
  await user.click(screen.getByRole("button", { name: "New shop" }));
  return within(screen.getByRole("dialog", { name: "New shop" }));
}

describe("CreateShopDialog", () => {
  beforeEach(() => {
    for (const call of Object.values(shopAdminApi)) vi.mocked(call).mockReset();
    vi.mocked(accessControlApi.getUsers).mockReset();
    vi.mocked(shopAdminApi.list).mockResolvedValue(paged([]));
    vi.mocked(accessControlApi.getUsers).mockResolvedValue(paged([deactivated, ravi]));
  });

  it("creates a Dharma shop without an owner and refreshes the list", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.create).mockResolvedValue(
      saved(partnerView({ name: "Dharma Samagri", operatedBy: "dharma", ownerUserId: null })),
    );
    const form = await openForm(user);
    expect(form.getByText(/New shops start inactive/)).toBeInTheDocument();
    expect(form.getByRole("combobox", { name: /Owner/ })).toBeInTheDocument();

    await user.click(form.getByRole("radio", { name: /Dharma shop/ }));
    expect(form.queryByRole("combobox", { name: /Owner/ })).toBeNull();

    await user.type(form.getByLabelText(/Shop name/), "Dharma Samagri");
    await user.type(form.getByLabelText("Description"), "Run by the Dharma team");
    await user.type(form.getByLabelText("Shop contact phone"), "(022) 2534-0000");
    await user.type(form.getByLabelText("Shop contact email"), "samagri@example.com");
    await user.type(form.getByLabelText("City"), "Pune");
    await user.click(form.getByRole("button", { name: "Create shop" }));

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(shopAdminApi.create).mock.calls[0]).toEqual([
      {
        name: "Dharma Samagri",
        operatedBy: "dharma",
        ownerUserId: null,
        description: "Run by the Dharma team",
        contactPhone: "(022) 2534-0000",
        contactEmail: "samagri@example.com",
        city: "Pune",
      },
    ]);
    expect(screen.getByRole("status")).toHaveTextContent(
      "Dharma Samagri was created. It stays inactive until you activate it.",
    );
    expect(shopAdminApi.list).toHaveBeenCalledTimes(2);
  });

  it("creates a partner shop with an owner found by server search, never showing a full phone", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.create).mockResolvedValue(saved(partnerView({ ownerUserId: ravi.id })));
    const form = await openForm(user);

    const owner = form.getByRole("combobox", { name: /Owner/ });
    await user.click(owner);
    const inactive = await screen.findByRole("option", { name: /Meena Iyer/ });
    expect(inactive).toHaveTextContent("+91******5678 · account deactivated");
    expect(inactive).toHaveAttribute("aria-disabled", "true");

    vi.mocked(accessControlApi.getUsers).mockResolvedValue(paged([ravi]));
    await user.type(owner, "Rav");
    await waitFor(() =>
      expect(accessControlApi.getUsers).toHaveBeenLastCalledWith(
        { search: "Rav", role: "POOJA_SHOP", sort: "name", page: 1, pageSize: 20 },
        expect.anything(),
      ),
    );
    await user.click(await screen.findByRole("option", { name: /Ravi Kumar/ }));
    expect(owner).toHaveValue("Ravi Kumar (+91******1234)");

    await user.type(form.getByLabelText(/Shop name/), "Ganesh Pooja Mart");
    await user.click(form.getByRole("button", { name: "Create shop" }));
    await waitFor(() => expect(shopAdminApi.create).toHaveBeenCalledOnce());
    expect(vi.mocked(shopAdminApi.create).mock.calls[0]?.[0]).toMatchObject({
      operatedBy: "partner",
      ownerUserId: "owner-2",
    });
    expect(document.body.textContent).not.toMatch(/\+91[\s-]?\d/);
  });

  it("cannot choose a deactivated owner, with a click or from the keyboard", async () => {
    const user = userEvent.setup();
    const form = await openForm(user);
    const owner = form.getByRole("combobox", { name: /Owner/ });
    await user.click(owner);

    // A click sent by a script or by assistive technology does not care about `pointer-events: none`.
    fireEvent.click(await screen.findByRole("option", { name: /Meena Iyer/ }));
    expect(owner).toHaveValue("");

    // The arrow keys skip the deactivated owner, who is first in the list.
    await user.clear(owner);
    await user.keyboard("{ArrowDown}{Enter}");
    expect(owner).toHaveValue("Ravi Kumar (+91******1234)");
  });

  it("lists every owner again after a search without a match was abandoned", async () => {
    const user = userEvent.setup();
    vi.mocked(accessControlApi.getUsers).mockImplementation(({ search }) =>
      Promise.resolve(paged(search ? [] : [deactivated, ravi])),
    );
    const form = await openForm(user);
    const owner = form.getByRole("combobox", { name: /Owner/ });
    await user.type(owner, "zzz");
    expect(await screen.findByText("No Pooja shop owner matches.")).toBeInTheDocument();

    await user.click(form.getByLabelText(/Shop name/));
    expect(owner).toHaveValue("");
    await user.click(owner);
    expect(await screen.findByRole("option", { name: /Ravi Kumar/ })).toBeInTheDocument();
  });

  it("checks every field like the server before sending anything", async () => {
    const user = userEvent.setup();
    const form = await openForm(user);
    await user.type(form.getByLabelText("Shop contact phone"), "12345");
    await user.type(form.getByLabelText("Shop contact email"), "orders@example");
    await user.click(form.getByRole("button", { name: "Create shop" }));

    expect(await form.findByText("Name is required.")).toBeInTheDocument();
    expect(form.getByText("Choose the owner of the partner shop.")).toBeInTheDocument();
    expect(form.getByText(/Enter a phone number of 7 to 15 digits/)).toBeInTheDocument();
    expect(form.getByText("Enter a valid email address.")).toBeInTheDocument();
    expect(shopAdminApi.create).not.toHaveBeenCalled();
  });

  it("shows the server's refusal of the owner on the owner field (409)", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.create).mockRejectedValueOnce(
      problem(409, "owner_not_eligible", { ownerUserId: ["This user's account is deactivated."] }),
    );
    const form = await openForm(user);
    await user.type(form.getByLabelText(/Shop name/), "Ganesh Pooja Mart");
    await user.click(form.getByRole("combobox", { name: /Owner/ }));
    await user.click(await screen.findByRole("option", { name: /Ravi Kumar/ }));
    await user.click(form.getByRole("button", { name: "Create shop" }));

    expect(
      await form.findByText("This user's account is deactivated.", { selector: "p" }),
    ).toBeInTheDocument();
    expect(form.getByRole("alert")).toHaveTextContent(/need an active account/);
    expect(form.getByRole("alert")).not.toHaveTextContent("server detail");
  });
});
