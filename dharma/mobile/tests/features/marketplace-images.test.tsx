import React from "react";
import { fireEvent, render } from "@testing-library/react-native";

import type { ProductCategory } from "../../src/api/catalog";
import { CategoryCard } from "../../src/features/marketplace/CategoryCard";
import { bannerPhoto, categoryPhoto } from "../../src/features/marketplace/marketplaceImages";
import { PromotionalBanner } from "../../src/features/marketplace/PromotionalBanner";
import { ProductImage } from "../../src/features/samagri/ProductImage";
import { getLocalProductImage } from "../../src/features/samagri/productImages";

const flowers = { id: "any-id", name: " Flowers ", sortOrder: 1 };
const hidden = { includeHiddenElements: true };

describe("image order", () => {
  it("product: the uploaded photo fills the frame without distortion; a photo that fails gives the placeholder", async () => {
    const screen = await render(<ProductImage imageReference="https://example.com/kit.jpg" />);
    const image = screen.getByTestId("product-photo", { includeHiddenElements: true });
    expect(image.props.source).toEqual({ uri: "https://example.com/kit.jpg" });
    expect(image.props.resizeMode).toBe("cover");
    await fireEvent(image, "error");
    expect(screen.queryByTestId("product-photo", { includeHiddenElements: true })).toBeNull();
    expect(screen.getByTestId("image-placeholder")).toBeTruthy();
  });

  it("product without an image: placeholder", async () => {
    const screen = await render(<ProductImage imageReference={null} />);
    expect(screen.getByTestId("image-placeholder")).toBeTruthy();
  });

  it("product of the seeded catalogue: its bundled photo", async () => {
    const screen = await render(<ProductImage imageReference="catalog/brass-diya-set.png" />);
    expect(screen.getByTestId("bundled-photo", hidden).props.source).toEqual(getLocalProductImage("catalog/brass-diya-set.png"));
  });

  it("category: bundled photo, else the product image, else the placeholder", async () => {
    const card = (category: ProductCategory, imageReference?: string) => <CategoryCard category={category} imageReference={imageReference} onPress={() => undefined} />;
    const unknown = { ...flowers, name: "Added later" };
    const screen = await render(card(unknown));
    expect(screen.getByTestId("image-placeholder")).toBeTruthy();
    await screen.rerender(card(unknown, "https://example.com/marigold.jpg"));
    expect(screen.getByTestId("product-photo", hidden)).toBeTruthy();
    await screen.rerender(card(flowers, "https://example.com/marigold.jpg"));
    expect(screen.getByTestId("bundled-photo", hidden).props.source).toEqual(categoryPhoto("flowers"));
  });

  it("every category of the seeded catalogue has a photo", () => {
    for (const name of ["Kits", "Diyas", "Flowers", "Incense", "More"]) expect(categoryPhoto(name)).toBeTruthy();
  });

  it("banner: shows the bundled photo", async () => {
    const screen = await render(<PromotionalBanner onPress={() => undefined} />);
    expect(screen.getByTestId("bundled-photo", hidden).props.source).toEqual(bannerPhoto);
  });
});
