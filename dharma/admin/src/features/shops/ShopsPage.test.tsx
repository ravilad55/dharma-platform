import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { AxiosError, AxiosHeaders } from "axios";
import { Route, Routes } from "react-router";

import { PortalRole } from "@/features/auth/roles";
import { productAdminApi, shopApi } from "@/features/catalog/api";
import { ProductsPage } from "@/features/catalog/ProductsPage";
import { paged, problem } from "@/features/catalog/testData";
import { renderAsSignedIn } from "@/test/render";

import { shopAdminApi } from "./api";
import { ShopsPage } from "./ShopsPage";
import { chooseRowAction } from "./testActions";
import { dharmaRow, partnerRow, partnerView, saved } from "./testData";

vi.mock("./api", () => ({
  shopAdminApi: {
    list: vi.fn(),
    get: vi.fn(),
    create: vi.fn(),
    update: vi.fn(),
    activate: vi.fn(),
    deactivate: vi.fn(),
    changeOwnership: vi.fn(),
  },
}));
// Only for the products page that "View products" opens.
vi.mock("@/features/catalog/api", () => ({
  categoryAdminApi: {},
  productAdminApi: { list: vi.fn(), categoryOptions: vi.fn() },
  shopApi: { listAll: vi.fn() },
}));

const firstPage = {
  page: 1,
  pageSize: 20,
  status: "all",
  sortBy: "name",
  sortDirection: "asc",
} as const;

async function rowOf(name: string) {
  return (await screen.findByRole("button", { name })).closest("tr")!;
}

describe("ShopsPage", () => {
  beforeEach(() => {
    for (const call of Object.values(shopAdminApi)) vi.mocked(call).mockReset();
    vi.mocked(shopAdminApi.list).mockResolvedValue(paged([partnerRow(), dharmaRow()]));
  });

  it("lists shops with their type, masked owner phone, states and product count", async () => {
    renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);

    expect(screen.getByRole("status", { name: "Loading shops" })).toBeInTheDocument();
    const partner = await rowOf("Ganesh Pooja Mart");
    for (const text of ["Partner", "Thane", "Asha Patel", "+91******3210"]) {
      expect(within(partner).getByText(text)).toBeInTheDocument();
    }
    expect(within(partner).getAllByText("Active")).toHaveLength(2); // the owner's account and the shop
    expect(
      within(partner).getByRole("link", { name: "View the 42 products of Ganesh Pooja Mart" }),
    ).toHaveAttribute("href", `/catalog/products?shopId=${partnerRow().id}`);

    const dharma = await rowOf("Dharma Samagri Store");
    for (const text of ["Dharma", "No owner", "Inactive", "0"]) {
      expect(within(dharma).getByText(text)).toBeInTheDocument();
    }
    expect(within(dharma).queryByRole("link")).toBeNull();
    // The server masks owner phones; nothing on the page looks like a full number.
    expect(document.body.textContent).not.toMatch(/\+91[\s-]?\d/);
    expect(shopAdminApi.list).toHaveBeenCalledWith(firstPage, expect.anything());
  });

  it("shows the empty state", async () => {
    vi.mocked(shopAdminApi.list).mockResolvedValue(paged([]));
    renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);
    expect(await screen.findByText("No shops found")).toBeInTheDocument();
  });

  it("shows a safe error and loads again on request", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.list)
      .mockRejectedValueOnce(
        new AxiosError("Network Error", "ERR_NETWORK", { headers: new AxiosHeaders() }),
      )
      .mockResolvedValueOnce(paged([partnerRow()]));
    renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);

    expect(await screen.findByRole("alert")).toHaveTextContent(/Unable to reach the Dharma server/);
    await user.click(screen.getByRole("button", { name: "Try again" }));
    expect(await rowOf("Ganesh Pooja Mart")).toBeInTheDocument();
  });

  it("searches and filters on the server, after checking the search length", async () => {
    const user = userEvent.setup();
    renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);
    await rowOf("Ganesh Pooja Mart");

    await user.click(screen.getByLabelText("Search by shop name"));
    await user.paste("x".repeat(101));
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    expect(await screen.findByText("Use 100 characters or fewer.")).toBeInTheDocument();
    expect(shopAdminApi.list).toHaveBeenCalledOnce();

    await user.clear(screen.getByLabelText("Search by shop name"));
    await user.type(screen.getByLabelText("Search by shop name"), "mart");
    await user.click(screen.getByRole("combobox", { name: "Operating type" }));
    await user.click(screen.getByRole("option", { name: "Partner" }));
    await user.click(screen.getByRole("combobox", { name: "Status" }));
    await user.click(screen.getByRole("option", { name: "Inactive" }));
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    await waitFor(() =>
      expect(shopAdminApi.list).toHaveBeenLastCalledWith(
        { ...firstPage, search: "mart", operatedBy: "partner", status: "inactive" },
        expect.anything(),
      ),
    );

    await user.click(screen.getByRole("button", { name: /clear|reset/i }));
    await waitFor(() =>
      expect(shopAdminApi.list).toHaveBeenLastCalledWith(
        { ...firstPage, search: "", operatedBy: "", status: "all" },
        expect.anything(),
      ),
    );
  });

  it("sorts and pages on the server", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.list).mockResolvedValue({ ...paged([partnerRow()]), totalCount: 45 });
    renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);
    await rowOf("Ganesh Pooja Mart");

    await user.click(screen.getByRole("button", { name: /^Shop\s*sorted ascending$/ }));
    await waitFor(() =>
      expect(shopAdminApi.list).toHaveBeenLastCalledWith(
        { ...firstPage, sortDirection: "desc" },
        expect.anything(),
      ),
    );
    await user.click(screen.getByRole("button", { name: "Last updated" }));
    await waitFor(() =>
      expect(shopAdminApi.list).toHaveBeenLastCalledWith(
        { ...firstPage, sortBy: "updatedAt" },
        expect.anything(),
      ),
    );

    await user.click(screen.getByRole("button", { name: "Go to next page" }));
    await waitFor(() =>
      expect(shopAdminApi.list).toHaveBeenLastCalledWith(
        { ...firstPage, sortBy: "updatedAt", page: 2 },
        expect.anything(),
      ),
    );
    await user.click(screen.getByRole("combobox", { name: /Rows per page/ }));
    await user.click(screen.getByRole("option", { name: "50" }));
    await waitFor(() =>
      expect(shopAdminApi.list).toHaveBeenLastCalledWith(
        { ...firstPage, sortBy: "updatedAt", page: 1, pageSize: 50 },
        expect.anything(),
      ),
    );
  });

  it("refreshes the list after an action and reports the result", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.list)
      .mockResolvedValueOnce(paged([dharmaRow()]))
      .mockResolvedValue(paged([dharmaRow({ isActive: true, version: "v1-201" })]));
    vi.mocked(shopAdminApi.activate).mockResolvedValue(
      saved(partnerView({ ...dharmaRow(), isActive: true })),
    );
    renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);

    await chooseRowAction(user, "Dharma Samagri Store", "Activate");
    const dialog = screen.getByRole("dialog", { name: "Activate shop?" });
    await user.click(within(dialog).getByRole("button", { name: "Activate" }));

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(shopAdminApi.activate).mock.calls[0]?.[0]).toEqual(dharmaRow());
    expect(screen.getByRole("status")).toHaveTextContent("Dharma Samagri Store is now active.");
    expect(shopAdminApi.list).toHaveBeenCalledTimes(2);

    const actions = screen.getByRole("button", { name: "Actions for Dharma Samagri Store" });
    expect(actions).toHaveFocus(); // back where the administrator was
    await user.click(actions);
    expect(screen.getAllByRole("menuitem").map((item) => item.textContent)).toEqual([
      "View details",
      "Edit profile",
      "Change ownership",
      "Deactivate",
    ]);
  });

  it("goes back to the last page that has shops when an action empties the current one", async () => {
    const user = userEvent.setup();
    const onlyOne = partnerRow();
    let active = true;
    vi.mocked(shopAdminApi.list).mockImplementation(({ page }) => {
      const totalCount = active ? 21 : 20;
      const items = page === 1 ? [dharmaRow()] : active ? [onlyOne] : [];
      return Promise.resolve({ ...paged(items), page, totalCount });
    });
    vi.mocked(shopAdminApi.deactivate).mockImplementation(() => {
      active = false;
      return Promise.resolve(saved(partnerView({ isActive: false })));
    });
    renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);
    await rowOf("Dharma Samagri Store");
    await user.click(screen.getByRole("button", { name: "Go to next page" }));
    await rowOf("Ganesh Pooja Mart");

    await chooseRowAction(user, "Ganesh Pooja Mart", "Deactivate");
    const dialog = within(screen.getByRole("dialog", { name: "Deactivate Ganesh Pooja Mart" }));
    await user.click(dialog.getByRole("combobox", { name: /Reason/ }));
    await user.click(screen.getByRole("option", { name: "Other" }));
    await user.click(dialog.getByRole("button", { name: "Deactivate shop" }));

    expect(await rowOf("Dharma Samagri Store")).toBeInTheDocument();
    expect(screen.getByText("1–20 of 20")).toBeInTheDocument();
    expect(screen.queryByText("No shops found")).toBeNull();
  });

  it("shows the loading state, not the last empty answer, while another search runs", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.list)
      .mockResolvedValueOnce(paged([]))
      .mockReturnValueOnce(new Promise(() => undefined));
    renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);
    await screen.findByText("No shops found");

    await user.type(screen.getByLabelText("Search by shop name"), "mart");
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    expect(await screen.findByRole("status", { name: "Loading shops" })).toBeInTheDocument();
    expect(screen.queryByText("No shops found")).toBeNull();
  });

  it("offers no changes to someone without the administrator role", async () => {
    renderAsSignedIn(<ShopsPage />, [PortalRole.PoojaShop]);
    await rowOf("Ganesh Pooja Mart");

    for (const name of ["New shop", "Actions for Ganesh Pooja Mart"]) {
      expect(screen.getByRole("button", { name })).toBeDisabled();
    }
  });

  it("opens the products page filtered to the shop, naming it even beyond the first 100", async () => {
    const user = userEvent.setup();
    vi.mocked(shopApi.listAll).mockResolvedValue([]);
    vi.mocked(productAdminApi.categoryOptions).mockResolvedValue([]);
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([]));
    renderAsSignedIn(
      <Routes>
        <Route path="/shops" element={<ShopsPage />} />
        <Route path="/catalog/products" element={<ProductsPage />} />
      </Routes>,
      [PortalRole.Admin],
      "/shops",
    );

    await user.click(
      await screen.findByRole("link", { name: "View the 42 products of Ganesh Pooja Mart" }),
    );
    expect(await screen.findByRole("heading", { name: "Products" })).toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: "Shop" })).toHaveTextContent("Ganesh Pooja Mart");
    await waitFor(() =>
      expect(productAdminApi.list).toHaveBeenCalledWith(
        { kind: "admin" },
        expect.objectContaining({ shopId: partnerRow().id, page: 1 }),
        expect.anything(),
      ),
    );
  });

  it("shows a message when the server says the change is not allowed", async () => {
    const user = userEvent.setup();
    vi.mocked(shopAdminApi.activate).mockRejectedValue(problem(403, "forbidden"));
    renderAsSignedIn(<ShopsPage />, [PortalRole.Admin]);

    await chooseRowAction(user, "Dharma Samagri Store", "Activate");
    const dialog = screen.getByRole("dialog", { name: "Activate shop?" });
    await user.click(within(dialog).getByRole("button", { name: "Activate" }));
    expect(await within(dialog).findByRole("alert")).toHaveTextContent(
      "You do not have permission to perform this action.",
    );
  });
});
