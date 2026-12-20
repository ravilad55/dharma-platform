import React from "react";
import { fireEvent, render } from "@testing-library/react-native";

import { CategoryCard } from "../../src/features/marketplace/CategoryCard";
import * as marketplaceImages from "../../src/features/marketplace/marketplaceImages";
import { PromotionalBanner } from "../../src/features/marketplace/PromotionalBanner";
import { ProductImage } from "../../src/features/samagri/ProductImage";

// Jest knows .svg files only as assets, not as components.
jest.mock("../../src/features/samagri/productImages", () => ({ getLocalProductImage: () => undefined }));

const flowers = { id: "any-id", name: " Flowers ", sortOrder: 1 };
const photo = { uri: "bundled" };
afterEach(() => jest.restoreAllMocks());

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

  it("category: bundled photo, else the product image, else the placeholder", async () => {
    const hidden = { includeHiddenElements: true };
    const card = (imageReference?: string) => <CategoryCard category={flowers} imageReference={imageReference} onPress={() => undefined} />;
    const screen = await render(card());
    expect(screen.getByTestId("image-placeholder")).toBeTruthy();
    await screen.rerender(card("https://example.com/marigold.jpg"));
    expect(screen.getByTestId("product-photo", hidden)).toBeTruthy();
    jest.spyOn(marketplaceImages, "categoryPhoto").mockReturnValue(photo);
    await screen.rerender(card("https://example.com/marigold.jpg"));
    expect(screen.getByTestId("bundled-photo", hidden).props.source).toEqual(photo);
  });

  it("banner: shows the bundled photo once there is one", async () => {
    const screen = await render(<PromotionalBanner onPress={() => undefined} />);
    expect(screen.queryByTestId("bundled-photo", { includeHiddenElements: true })).toBeNull();
    jest.replaceProperty(marketplaceImages, "bannerPhoto", photo);
    await screen.rerender(<PromotionalBanner onPress={() => undefined} />);
    expect(screen.getByTestId("bundled-photo", { includeHiddenElements: true }).props.source).toEqual(photo);
  });
});
