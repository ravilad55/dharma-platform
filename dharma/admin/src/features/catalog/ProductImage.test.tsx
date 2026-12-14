import { screen, waitFor } from "@testing-library/react";

import { PortalRole } from "@/features/auth/roles";
import { renderAsSignedIn } from "@/test/render";

import type * as ImageSourceModule from "./imageSource";
import { fetchApiImage } from "./imageSource";
import { ProductImage } from "./ProductImage";
import { problem } from "./testData";

vi.mock("./imageSource", async (importOriginal) => ({
  ...(await importOriginal<typeof ImageSourceModule>()),
  fetchApiImage: vi.fn(),
}));

describe("ProductImage", () => {
  beforeEach(() => {
    vi.mocked(fetchApiImage).mockReset();
    URL.createObjectURL = vi.fn(() => "blob:product-image");
    URL.revokeObjectURL = vi.fn();
  });

  it("downloads API images with the user's credentials and shows them", async () => {
    const path = "/api/v1/admin/products/p1/image?v=abc";
    vi.mocked(fetchApiImage).mockResolvedValue(
      new Blob([new Uint8Array([1])], { type: "image/png" }),
    );
    const view = renderAsSignedIn(
      <ProductImage imageUrl={path} alt="Current image of Lamp" variant="preview" />,
      [PortalRole.Admin],
    );

    expect(screen.getByLabelText("Loading image")).toBeInTheDocument();
    expect(await screen.findByRole("img", { name: "Current image of Lamp" })).toHaveAttribute(
      "src",
      "blob:product-image",
    );
    expect(vi.mocked(fetchApiImage).mock.calls[0]?.[0]).toBe(path);

    view.unmount();
    expect(URL.revokeObjectURL).toHaveBeenCalledWith("blob:product-image");
  });

  it("shows a placeholder when the image is missing or not allowed", async () => {
    vi.mocked(fetchApiImage).mockRejectedValue(problem(404, "image_not_found"));
    renderAsSignedIn(
      <ProductImage
        imageUrl="/api/v1/partner/shops/s/products/p/image?v=1"
        alt="x"
        variant="preview"
      />,
      [PortalRole.PoojaShop],
    );
    expect(await screen.findByText("The image could not be shown.")).toBeInTheDocument();
    expect(screen.queryByRole("img")).toBeNull();
  });

  it("never fetches references the portal cannot show, and explains a missing image", async () => {
    renderAsSignedIn(
      <ProductImage imageUrl="catalog/sandalwood-incense.png" alt="x" variant="preview" />,
      [PortalRole.Admin],
    );
    expect(screen.getByText("The image could not be shown.")).toBeInTheDocument();
    renderAsSignedIn(<ProductImage imageUrl={null} alt="x" variant="preview" />, [
      PortalRole.Admin,
    ]);
    expect(screen.getByText("This product has no image.")).toBeInTheDocument();
    await waitFor(() => expect(fetchApiImage).not.toHaveBeenCalled());
  });

  it("loads external URLs directly, without credentials", () => {
    renderAsSignedIn(
      <ProductImage imageUrl="https://cdn.example/lamp.png" alt="Lamp" variant="preview" />,
      [PortalRole.Admin],
    );
    expect(screen.getByRole("img", { name: "Lamp" })).toHaveAttribute(
      "src",
      "https://cdn.example/lamp.png",
    );
    expect(fetchApiImage).not.toHaveBeenCalled();
  });
});
