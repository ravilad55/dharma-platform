import { resolveRemoteProductImageUri } from "../../src/features/samagri/remoteProductImage";

describe("resolveRemoteProductImageUri", () => {
  it("resolves uploaded image paths against the API origin", () => {
    expect(resolveRemoteProductImageUri("/api/v1/products/p1/image?v=abc", "http://192.168.1.20:5000/api/v1")).toBe(
      "http://192.168.1.20:5000/api/v1/products/p1/image?v=abc",
    );
    expect(resolveRemoteProductImageUri("/api/v1/products/p1/image?v=abc", "https://api.dharma.example/api/v1")).toBe(
      "https://api.dharma.example/api/v1/products/p1/image?v=abc",
    );
  });

  it("keeps absolute URLs and ignores bundled or missing references", () => {
    expect(resolveRemoteProductImageUri("https://cdn.example/a.png", "http://localhost:5000/api/v1")).toBe("https://cdn.example/a.png");
    expect(resolveRemoteProductImageUri("catalog/marigold-flowers.png", "http://localhost:5000/api/v1")).toBeUndefined();
    expect(resolveRemoteProductImageUri(null, "http://localhost:5000/api/v1")).toBeUndefined();
    expect(resolveRemoteProductImageUri("/api/v1/products/p1/image", "not-a-url")).toBeUndefined();
  });
});
