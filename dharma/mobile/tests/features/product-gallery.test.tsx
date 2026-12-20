import React from "react";
import { fireEvent, render } from "@testing-library/react-native";

import { ProductGallery } from "../../src/features/marketplace/ProductGallery";

// Jest knows .svg files only as assets, not as components.
jest.mock("../../src/features/samagri/productImages", () => ({ getLocalProductImage: () => undefined }));

const hidden = { includeHiddenElements: true };
const urls = (count: number) => Array.from({ length: count }, (_, index) => `https://example.com/${index + 1}.jpg`);
const gallery = (images: string[]) => render(<ProductGallery images={images} name="Brass Diya" size={300} />);

describe("product gallery", () => {
  it("one image: square, no indicators, and a sign while it is loading", async () => {
    const screen = await gallery(urls(1));
    expect(screen.getByLabelText("Brass Diya")).toHaveStyle({ width: 300, height: 300 });
    expect(screen.queryByTestId("gallery-pages")).toBeNull();
    expect(screen.queryByTestId("gallery-dot-active")).toBeNull();
    expect(screen.getByTestId("image-loading", hidden)).toBeTruthy();
    const image = screen.getByTestId("product-photo", hidden);
    expect(image.props.resizeMode).toBe("cover");
    await fireEvent(image, "load");
    expect(screen.queryByTestId("image-loading", hidden)).toBeNull();
  });

  it("no image, or one that cannot be loaded: placeholder", async () => {
    const none = await gallery([]);
    expect(none.getByTestId("image-placeholder", hidden)).toBeTruthy();
    await none.unmount();
    const broken = await gallery(urls(1));
    await fireEvent(broken.getByTestId("product-photo", hidden), "error");
    expect(broken.getByTestId("image-placeholder", hidden)).toBeTruthy();
    expect(broken.queryByTestId("image-loading", hidden)).toBeNull();
  });

  it("several images: one page each, and the indicator follows the swipe", async () => {
    const screen = await gallery(urls(3));
    expect(screen.getByLabelText("Brass Diya, image 1 of 3")).toBeTruthy();
    const pages = screen.getByTestId("gallery-pages");
    expect(pages.props.pagingEnabled).toBe(true);
    const active = () => screen.getAllByTestId(/^gallery-dot/).findIndex((dot) => dot.props.testID === "gallery-dot-active");
    expect(screen.getAllByTestId(/^gallery-dot/)).toHaveLength(3);
    expect(active()).toBe(0);
    await fireEvent.scroll(pages, { nativeEvent: { contentOffset: { x: 600, y: 0 }, contentSize: { width: 900, height: 300 }, layoutMeasurement: { width: 300, height: 300 } } });
    expect(active()).toBe(2);
  });

  it("many images: a counter instead of dots", async () => {
    const screen = await gallery(urls(12));
    expect(screen.queryByTestId("gallery-dot")).toBeNull();
    expect(screen.getByText("1 / 12")).toBeTruthy();
  });
});
