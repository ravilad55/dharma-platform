import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

import { PortalRole } from "@/features/auth/roles";
import { renderAsSignedIn } from "@/test/render";

import { inventoryApi } from "@/features/inventory/api";
import { detail, inventoryItem } from "@/features/inventory/testData";

import { productAdminApi, shopApi } from "./api";
import { ProductCatalogView } from "./ProductCatalogView";
import { paged, problem, product } from "./testData";
import type { ProductScope } from "./types";

vi.mock("./api", () => ({
  categoryAdminApi: {},
  productAdminApi: {
    list: vi.fn(),
    create: vi.fn(),
    update: vi.fn(),
    setActive: vi.fn(),
    review: vi.fn(),
    setImage: vi.fn(),
    removeImage: vi.fn(),
    categoryOptions: vi.fn(),
  },
  shopApi: { listAll: vi.fn(), listOwned: vi.fn() },
}));

vi.mock("@/features/inventory/api", () => ({
  inventoryApi: { get: vi.fn(), listMovements: vi.fn() },
}));

const adminScope: ProductScope = { kind: "admin" };
const shopScope: ProductScope = { kind: "shop", shopId: "shop-1" };

const approved = product();
const pending = product({
  id: "prod-2",
  name: "Sandal incense",
  sku: "INC-2",
  shopId: "shop-2",
  shopName: "Ganesh Pooja Mart",
  approvalStatus: "pending_review",
  isCustomerVisible: false,
  version: "v1-201",
});

function rowOf(name: string) {
  return screen.getByText(name, { selector: "span" }).closest("tr")!;
}

describe("ProductCatalogView", () => {
  beforeEach(() => {
    for (const fn of Object.values(productAdminApi)) vi.mocked(fn).mockReset();
    vi.mocked(shopApi.listAll).mockReset();
    vi.mocked(productAdminApi.categoryOptions).mockResolvedValue([
      { id: "cat-1", name: "Diyas", description: null, sortOrder: 1 },
    ]);
    vi.mocked(shopApi.listAll).mockResolvedValue([
      { id: "shop-1", name: "Lakshmi Stores", ownerUserId: "owner-1", isActive: true },
      { id: "shop-2", name: "Ganesh Pooja Mart", ownerUserId: "owner-2", isActive: true },
    ]);
  });

  it("shows administrators every shop's products with review state and visibility", async () => {
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([approved, pending]));
    renderAsSignedIn(<ProductCatalogView scope={adminScope} />, [PortalRole.Admin]);

    expect(screen.getByRole("status", { name: "Loading products" })).toBeInTheDocument();
    await screen.findByText("Sandal incense", { selector: "span" });
    const row = rowOf("Sandal incense");
    expect(within(row).getByText("Ganesh Pooja Mart")).toBeInTheDocument();
    expect(within(row).getByText("Pending review")).toBeInTheDocument();
    expect(within(row).getByText("No")).toBeInTheDocument();
    expect(within(row).getByText("₹49.50")).toBeInTheDocument();
    expect(
      within(rowOf("Clay diya")).getByRole("button", { name: "Approve Clay diya" }),
    ).toBeDisabled();
    expect(productAdminApi.list).toHaveBeenCalledWith(
      adminScope,
      { page: 1, pageSize: 20, status: "all", sort: "-updatedAt" },
      expect.anything(),
    );
  });

  it("filters by shop and review state", async () => {
    const user = userEvent.setup();
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([pending]));
    renderAsSignedIn(<ProductCatalogView scope={adminScope} />, [PortalRole.Admin]);
    await screen.findByText("Sandal incense", { selector: "span" });

    await user.click(screen.getByRole("combobox", { name: "Shop" }));
    await user.click(await screen.findByRole("option", { name: "Ganesh Pooja Mart" }));
    await user.click(screen.getByRole("combobox", { name: "Review" }));
    await user.click(screen.getByRole("option", { name: "Pending review" }));
    await user.click(screen.getByRole("button", { name: "Apply filters" }));

    await waitFor(() =>
      expect(productAdminApi.list).toHaveBeenLastCalledWith(
        adminScope,
        expect.objectContaining({ shopId: "shop-2", approval: "pending_review", page: 1 }),
        expect.anything(),
      ),
    );
  });

  it("approves a pending product after confirmation with the version it showed", async () => {
    const user = userEvent.setup();
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([pending]));
    vi.mocked(productAdminApi.review).mockResolvedValue({ ...pending, approvalStatus: "approved" });
    renderAsSignedIn(<ProductCatalogView scope={adminScope} />, [PortalRole.Admin]);

    await user.click(await screen.findByRole("button", { name: "Approve Sandal incense" }));
    const dialog = screen.getByRole("dialog", { name: "Approve product?" });
    await user.click(within(dialog).getByRole("button", { name: "Approve" }));

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(productAdminApi.review).mock.calls[0]).toEqual([pending, "approve"]);
    await waitFor(() => expect(productAdminApi.list).toHaveBeenCalledTimes(2));
  });

  it("gives shop owners their shop's products without shop column or review actions", async () => {
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([pending]));
    renderAsSignedIn(<ProductCatalogView scope={shopScope} />, [PortalRole.PoojaShop]);

    await screen.findByText("Sandal incense", { selector: "span" });
    expect(screen.queryByRole("columnheader", { name: "Shop" })).toBeNull();
    expect(screen.queryByRole("combobox", { name: "Shop" })).toBeNull();
    expect(screen.queryByRole("button", { name: /^Approve/ })).toBeNull();
    expect(screen.queryByRole("button", { name: /^Reject/ })).toBeNull();
    expect(shopApi.listAll).not.toHaveBeenCalled();
    expect(vi.mocked(productAdminApi.list).mock.calls[0]?.[0]).toEqual(shopScope);
  });

  it("lets an owner create a product, validating locally and showing a SKU conflict", async () => {
    const user = userEvent.setup();
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([]));
    vi.mocked(productAdminApi.create)
      .mockRejectedValueOnce(
        problem(409, "sku_taken", { sku: ["Another product of this shop already uses this SKU."] }),
      )
      .mockResolvedValueOnce(product({ name: "Brass lamp", approvalStatus: "pending_review" }));
    renderAsSignedIn(<ProductCatalogView scope={shopScope} />, [PortalRole.PoojaShop]);
    expect(await screen.findByText("No products found")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "New product" }));
    const dialog = screen.getByRole("dialog", { name: "New product" });
    expect(dialog).toHaveTextContent("New products are reviewed by Dharma");
    expect(within(dialog).queryByRole("combobox", { name: "Shop" })).toBeNull();

    await user.type(within(dialog).getByLabelText(/^Name/), "Brass lamp");
    await user.type(within(dialog).getByLabelText(/^SKU/), "lamp 1");
    await user.type(within(dialog).getByLabelText(/^Price/), "10.999");
    await user.click(within(dialog).getByRole("button", { name: "Create product" }));
    expect(await within(dialog).findByText("Choose a category.")).toBeInTheDocument();
    expect(within(dialog).getByText(/starting with a letter or digit/)).toBeInTheDocument();
    expect(within(dialog).getByText(/at most two decimals/)).toBeInTheDocument();
    expect(productAdminApi.create).not.toHaveBeenCalled();

    await user.click(within(dialog).getByRole("combobox", { name: /Category/ }));
    await user.click(await screen.findByRole("option", { name: "Diyas" }));
    await user.clear(within(dialog).getByLabelText(/^SKU/));
    await user.type(within(dialog).getByLabelText(/^SKU/), "LAMP-1");
    await user.clear(within(dialog).getByLabelText(/^Price/));
    await user.type(within(dialog).getByLabelText(/^Price/), "250");
    await user.click(within(dialog).getByRole("button", { name: "Create product" }));
    expect(
      await within(dialog).findByText("Another product of this shop already uses this SKU.", {
        selector: "p",
      }),
    ).toBeInTheDocument();

    await user.click(within(dialog).getByRole("button", { name: "Create product" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(productAdminApi.create).mock.calls[1]).toEqual([
      shopScope,
      {
        categoryId: "cat-1",
        name: "Brass lamp",
        description: null,
        sku: "LAMP-1",
        price: 250,
        isAvailable: true,
        shopId: undefined,
      },
    ]);
  });

  it("requires administrators to choose the shop of a new product", async () => {
    const user = userEvent.setup();
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([]));
    vi.mocked(productAdminApi.create).mockResolvedValue(product());
    renderAsSignedIn(<ProductCatalogView scope={adminScope} />, [PortalRole.Admin]);
    await screen.findByText("No products found");

    await user.click(screen.getByRole("button", { name: "New product" }));
    const dialog = screen.getByRole("dialog", { name: "New product" });
    await user.type(within(dialog).getByLabelText(/^Name/), "Clay diya");
    await user.type(within(dialog).getByLabelText(/^SKU/), "DIYA-1");
    await user.type(within(dialog).getByLabelText(/^Price/), "49.50");
    await user.click(within(dialog).getByRole("combobox", { name: /Category/ }));
    await user.click(await screen.findByRole("option", { name: "Diyas" }));
    await user.click(within(dialog).getByRole("button", { name: "Create product" }));
    expect(await within(dialog).findByText("Choose a shop.")).toBeInTheDocument();

    await user.click(within(dialog).getByRole("combobox", { name: /Shop/ }));
    await user.click(await screen.findByRole("option", { name: "Lakshmi Stores" }));
    await user.click(within(dialog).getByRole("button", { name: "Create product" }));
    await waitFor(() => expect(productAdminApi.create).toHaveBeenCalledOnce());
    expect(vi.mocked(productAdminApi.create).mock.calls[0]?.[1]).toMatchObject({
      shopId: "shop-1",
      price: 49.5,
    });
  });

  it("edits a product, keeping its inactive category selectable", async () => {
    const user = userEvent.setup();
    const inOldCategory = product({
      categoryId: "cat-old",
      categoryName: "Old",
      categoryIsActive: false,
    });
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([inOldCategory]));
    vi.mocked(productAdminApi.update).mockResolvedValue({ ...inOldCategory, price: 55 });
    renderAsSignedIn(<ProductCatalogView scope={shopScope} />, [PortalRole.PoojaShop]);

    await user.click(await screen.findByRole("button", { name: "Edit Clay diya" }));
    const dialog = screen.getByRole("dialog", { name: "Edit Clay diya" });
    expect(dialog).toHaveTextContent("send it back for review");
    expect(within(dialog).getByRole("combobox", { name: /Category/ })).toHaveTextContent(
      "Old (inactive)",
    );
    expect(within(dialog).getByLabelText(/^Price/)).toHaveValue("49.50");
    await user.clear(within(dialog).getByLabelText(/^Price/));
    await user.type(within(dialog).getByLabelText(/^Price/), "55");
    await user.click(within(dialog).getByRole("button", { name: "Save changes" }));

    await waitFor(() => expect(productAdminApi.update).toHaveBeenCalledOnce());
    expect(vi.mocked(productAdminApi.update).mock.calls[0]).toEqual([
      shopScope,
      inOldCategory,
      expect.objectContaining({ categoryId: "cat-old", price: 55, sku: "DIYA-1" }),
    ]);
  });

  it("refuses unsupported or oversized images before uploading", async () => {
    const user = userEvent.setup({ applyAccept: false });
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([approved]));
    vi.mocked(productAdminApi.setImage).mockResolvedValue({
      ...approved,
      imageUrl: "https://media.test/x.png",
    });
    renderAsSignedIn(<ProductCatalogView scope={shopScope} />, [PortalRole.PoojaShop]);

    await user.click(await screen.findByRole("button", { name: "Image for Clay diya" }));
    const dialog = screen.getByRole("dialog", { name: "Image for Clay diya" });
    expect(dialog).toHaveTextContent("sends it back for review");
    const input = within(dialog).getByLabelText(/New image/);
    const upload = within(dialog).getByRole("button", { name: "Upload image" });

    await user.upload(input, new File(["<svg/>"], "x.svg", { type: "image/svg+xml" }));
    expect(within(dialog).getByText("Use a JPEG, PNG or WebP image.")).toBeInTheDocument();
    expect(upload).toBeDisabled();

    const big = new File([new Uint8Array(5 * 1024 * 1024 + 1)], "big.png", { type: "image/png" });
    await user.upload(input, big);
    expect(within(dialog).getByText("Images can be at most 5 MB.")).toBeInTheDocument();
    expect(upload).toBeDisabled();

    const png = new File([new Uint8Array([0x89, 0x50, 0x4e, 0x47])], "ok.png", {
      type: "image/png",
    });
    await user.upload(input, png);
    await user.click(upload);
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(productAdminApi.setImage).mock.calls[0]).toEqual([shopScope, approved, png]);
  });

  it("shows the server's reason when an upload is refused", async () => {
    const user = userEvent.setup();
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([approved]));
    vi.mocked(productAdminApi.setImage).mockRejectedValue(problem(415, "image_type_unsupported"));
    renderAsSignedIn(<ProductCatalogView scope={adminScope} />, [PortalRole.Admin]);

    await user.click(await screen.findByRole("button", { name: "Image for Clay diya" }));
    const dialog = screen.getByRole("dialog", { name: "Image for Clay diya" });
    await user.upload(
      within(dialog).getByLabelText(/New image/),
      new File(["fake"], "fake.jpg", { type: "image/jpeg" }),
    );
    await user.click(within(dialog).getByRole("button", { name: "Upload image" }));
    expect(await within(dialog).findByRole("alert")).toHaveTextContent(
      "Use a JPEG, PNG or WebP image.",
    );
  });

  it("opens the stock of a product with the administrators' scope", async () => {
    const user = userEvent.setup();
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([approved]));
    vi.mocked(inventoryApi.get).mockReset().mockResolvedValue(detail(inventoryItem()));
    renderAsSignedIn(<ProductCatalogView scope={adminScope} />, [PortalRole.Admin]);

    await user.click(await screen.findByRole("button", { name: "Stock of Clay diya" }));
    const drawer = screen.getByRole("dialog", { name: "Stock: Clay diya" });
    expect(await within(drawer).findByRole("region", { name: "On hand" })).toHaveTextContent("62");
    expect(inventoryApi.get).toHaveBeenCalledWith(adminScope, "prod-1", expect.anything());

    await user.click(within(drawer).getByRole("button", { name: "Close stock details" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    // Read-only: the product list is not reloaded and nothing was changed.
    expect(productAdminApi.list).toHaveBeenCalledTimes(1);
  });

  it("opens an owner's stock through the owner's shop", async () => {
    const user = userEvent.setup();
    vi.mocked(productAdminApi.list).mockResolvedValue(paged([approved]));
    vi.mocked(inventoryApi.get).mockReset().mockResolvedValue(detail(inventoryItem()));
    renderAsSignedIn(<ProductCatalogView scope={shopScope} />, [PortalRole.PoojaShop]);

    await user.click(await screen.findByRole("button", { name: "Stock of Clay diya" }));
    await screen.findByRole("region", { name: "On hand" });
    expect(inventoryApi.get).toHaveBeenCalledWith(shopScope, "prod-1", expect.anything());
  });
});
