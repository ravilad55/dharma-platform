import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { AxiosError, AxiosHeaders } from "axios";

import { PortalRole } from "@/features/auth/roles";
import { renderAsSignedIn } from "@/test/render";

import { categoryAdminApi } from "./api";
import { CategoriesPage } from "./CategoriesPage";
import { category, paged, problem } from "./testData";

vi.mock("./api", () => ({
  categoryAdminApi: { list: vi.fn(), create: vi.fn(), update: vi.fn(), setActive: vi.fn() },
  productAdminApi: {},
  shopApi: {},
}));

const active = category();
const inactive = category({
  id: "cat-2",
  name: "Incense",
  description: null,
  isActive: false,
  productCount: 1,
  activeProductCount: 0,
  version: "v1-300",
});

function rowOf(name: string) {
  return screen.getByText(name, { selector: "span" }).closest("tr")!;
}

describe("CategoriesPage", () => {
  beforeEach(() => {
    vi.mocked(categoryAdminApi.list).mockReset();
    vi.mocked(categoryAdminApi.create).mockReset();
    vi.mocked(categoryAdminApi.update).mockReset();
    vi.mocked(categoryAdminApi.setActive).mockReset();
  });

  it("lists active and inactive categories with their product counts", async () => {
    vi.mocked(categoryAdminApi.list).mockResolvedValue(paged([active, inactive]));
    renderAsSignedIn(<CategoriesPage />, [PortalRole.Admin]);

    expect(screen.getByRole("status", { name: "Loading categories" })).toBeInTheDocument();
    await screen.findByText("Diyas", { selector: "span" });
    expect(within(rowOf("Diyas")).getByText("3 (2)")).toBeInTheDocument();
    expect(within(rowOf("Incense")).getByText("Inactive")).toBeInTheDocument();
    expect(
      within(rowOf("Incense")).getByRole("button", { name: "Activate Incense" }),
    ).toBeEnabled();
    expect(categoryAdminApi.list).toHaveBeenCalledWith(
      { page: 1, pageSize: 20, status: "all", sort: "sortOrder" },
      expect.anything(),
    );
  });

  it("filters by status and validates the search", async () => {
    const user = userEvent.setup();
    vi.mocked(categoryAdminApi.list).mockResolvedValue(paged([inactive]));
    renderAsSignedIn(<CategoriesPage />, [PortalRole.Admin]);
    await screen.findByText("Incense", { selector: "span" });

    await user.type(screen.getByLabelText("Search by name"), "x".repeat(101));
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    expect(await screen.findByText("Use 100 characters or fewer.")).toBeInTheDocument();

    await user.clear(screen.getByLabelText("Search by name"));
    await user.click(screen.getByRole("combobox", { name: "Status" }));
    await user.click(screen.getByRole("option", { name: "Inactive" }));
    await user.click(screen.getByRole("button", { name: "Apply filters" }));
    await waitFor(() =>
      expect(categoryAdminApi.list).toHaveBeenLastCalledWith(
        { page: 1, pageSize: 20, status: "inactive", sort: "sortOrder", search: "" },
        expect.anything(),
      ),
    );
  });

  it("creates a category, validating locally and showing the server's field message", async () => {
    const user = userEvent.setup();
    vi.mocked(categoryAdminApi.list).mockResolvedValue(paged([active]));
    vi.mocked(categoryAdminApi.create)
      .mockRejectedValueOnce(
        problem(409, "category_name_taken", { name: ["Another category already uses this name."] }),
      )
      .mockResolvedValueOnce(category({ id: "cat-9", name: "Flowers" }));
    renderAsSignedIn(<CategoriesPage />, [PortalRole.Admin]);
    await screen.findByText("Diyas", { selector: "span" });

    await user.click(screen.getByRole("button", { name: "New category" }));
    const dialog = screen.getByRole("dialog", { name: "New category" });
    await user.clear(within(dialog).getByLabelText(/Display order/));
    await user.type(within(dialog).getByLabelText(/Display order/), "-1");
    await user.click(within(dialog).getByRole("button", { name: "Create category" }));
    expect(await within(dialog).findByText("Name is required.")).toBeInTheDocument();
    expect(within(dialog).getByText("Enter a whole number from 0 to 9999.")).toBeInTheDocument();
    expect(categoryAdminApi.create).not.toHaveBeenCalled();

    await user.type(within(dialog).getByLabelText(/Name/), "Flowers");
    await user.clear(within(dialog).getByLabelText(/Display order/));
    await user.type(within(dialog).getByLabelText(/Display order/), "5");
    await user.click(within(dialog).getByRole("button", { name: "Create category" }));
    expect(
      await within(dialog).findByText("Another category already uses this name.", {
        selector: "p",
      }),
    ).toBeInTheDocument();
    expect(within(dialog).getByRole("alert")).not.toHaveTextContent("server detail");

    await user.click(within(dialog).getByRole("button", { name: "Create category" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(categoryAdminApi.create).mock.calls[1]?.[0]).toEqual({
      name: "Flowers",
      description: null,
      sortOrder: 5,
    });
    expect(screen.getByRole("status")).toHaveTextContent("Flowers was saved.");
  });

  it("edits with the category it was opened with (its version)", async () => {
    const user = userEvent.setup();
    vi.mocked(categoryAdminApi.list).mockResolvedValue(paged([active]));
    vi.mocked(categoryAdminApi.update).mockResolvedValue(category({ name: "Clay diyas" }));
    renderAsSignedIn(<CategoriesPage />, [PortalRole.Admin]);

    await user.click(await screen.findByRole("button", { name: "Edit Diyas" }));
    const dialog = screen.getByRole("dialog", { name: "Edit Diyas" });
    expect(within(dialog).getByLabelText(/Name/)).toHaveValue("Diyas");
    await user.clear(within(dialog).getByLabelText(/Name/));
    await user.type(within(dialog).getByLabelText(/Name/), "Clay diyas");
    await user.click(within(dialog).getByRole("button", { name: "Save changes" }));

    await waitFor(() => expect(categoryAdminApi.update).toHaveBeenCalledOnce());
    expect(vi.mocked(categoryAdminApi.update).mock.calls[0]).toEqual([
      active,
      { name: "Clay diyas", description: "Lamps", sortOrder: 1 },
    ]);
  });

  it("deactivates after confirmation and reports a concurrent change (412)", async () => {
    const user = userEvent.setup();
    vi.mocked(categoryAdminApi.list).mockResolvedValue(paged([active]));
    vi.mocked(categoryAdminApi.setActive)
      .mockRejectedValueOnce(problem(412, "version_mismatch"))
      .mockResolvedValueOnce(category({ isActive: false }));
    renderAsSignedIn(<CategoriesPage />, [PortalRole.Admin]);

    await user.click(await screen.findByRole("button", { name: "Deactivate Diyas" }));
    const dialog = screen.getByRole("dialog", { name: "Deactivate category?" });
    expect(dialog).toHaveTextContent("2 active product(s)");
    await user.click(within(dialog).getByRole("button", { name: "Deactivate" }));
    expect(await within(dialog).findByRole("alert")).toHaveTextContent(
      "This item was changed by someone else. Refresh and try again.",
    );
    // The list is refreshed so the next attempt uses the latest version.
    await waitFor(() => expect(categoryAdminApi.list).toHaveBeenCalledTimes(2));

    await user.click(within(dialog).getByRole("button", { name: "Deactivate" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(vi.mocked(categoryAdminApi.setActive).mock.calls[0]).toEqual([active, false]);
    expect(screen.getByRole("status")).toHaveTextContent("Diyas is now inactive.");
  });

  it("shows the empty state", async () => {
    vi.mocked(categoryAdminApi.list).mockResolvedValue(paged([]));
    renderAsSignedIn(<CategoriesPage />, [PortalRole.Admin]);
    expect(await screen.findByText("No categories found")).toBeInTheDocument();
  });

  it("shows a safe error and retries", async () => {
    const user = userEvent.setup();
    vi.mocked(categoryAdminApi.list)
      .mockRejectedValueOnce(
        new AxiosError("Network Error", "ERR_NETWORK", { headers: new AxiosHeaders() }),
      )
      .mockResolvedValueOnce(paged([active]));
    renderAsSignedIn(<CategoriesPage />, [PortalRole.Admin]);

    expect(await screen.findByRole("alert")).toHaveTextContent(/Unable to reach the Dharma server/);
    await user.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByText("Diyas", { selector: "span" })).toBeInTheDocument();
  });
});
