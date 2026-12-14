import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { AxiosError, AxiosHeaders } from "axios";

import { PortalRole } from "@/features/auth/roles";
import { renderAsSignedIn } from "@/test/render";

import { catalogApi } from "./api";
import { CategoriesPage } from "./CategoriesPage";

vi.mock("./api", () => ({ catalogApi: { getCategories: vi.fn(), getProducts: vi.fn() } }));

describe("CategoriesPage", () => {
  it("renders categories from the API", async () => {
    vi.mocked(catalogApi.getCategories).mockResolvedValue([
      { id: "c1", name: "Diyas", description: "Lamps", sortOrder: 1 },
    ]);
    renderAsSignedIn(<CategoriesPage />, [PortalRole.Admin]);

    expect(screen.getByRole("status", { name: "Loading categories" })).toBeInTheDocument();
    expect(await screen.findByRole("cell", { name: "Diyas" })).toBeInTheDocument();
  });

  it("shows the empty state", async () => {
    vi.mocked(catalogApi.getCategories).mockResolvedValue([]);
    renderAsSignedIn(<CategoriesPage />, [PortalRole.Admin]);
    expect(await screen.findByText("No categories")).toBeInTheDocument();
  });

  it("shows a safe error and retries", async () => {
    const user = userEvent.setup();
    vi.mocked(catalogApi.getCategories)
      .mockRejectedValueOnce(
        new AxiosError("Network Error", "ERR_NETWORK", { headers: new AxiosHeaders() }),
      )
      .mockResolvedValueOnce([{ id: "c1", name: "Incense", description: null, sortOrder: 2 }]);
    renderAsSignedIn(<CategoriesPage />, [PortalRole.Admin]);

    expect(await screen.findByRole("alert")).toHaveTextContent(/Unable to reach the Dharma server/);
    await user.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("cell", { name: "Incense" })).toBeInTheDocument();
  });
});
