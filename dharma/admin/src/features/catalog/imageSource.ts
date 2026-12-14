import { apiClient } from "@/api/client";
import { env } from "@/config/env";

/**
 * How a product's `imageUrl` is shown:
 * - "api": an image endpoint of the Dharma API (e.g. `/api/v1/admin/products/{id}/image?v=…`). It
 *   requires the signed-in user's token, so it is fetched through the API client, never `<img src>`.
 * - "external": an absolute http(s) URL from older data; loaded directly, without credentials.
 * - "none": no image, or a reference only the mobile app can resolve (bundled seed images).
 */
export type ProductImageSource =
  { kind: "api"; path: string } | { kind: "external"; url: string } | { kind: "none" };

export function productImageSource(imageUrl: string | null | undefined): ProductImageSource {
  if (!imageUrl) return { kind: "none" };
  if (imageUrl.startsWith("/api/")) return { kind: "api", path: imageUrl };
  if (/^https?:\/\//i.test(imageUrl)) return { kind: "external", url: imageUrl };
  return { kind: "none" };
}

/** Origin of the API (empty when the portal calls it on its own origin, e.g. through the dev proxy). */
function apiOrigin(): string {
  return /^https?:\/\//i.test(env.apiBaseUrl) ? new URL(env.apiBaseUrl).origin : "";
}

/** Downloads an API image with the user's token (and the client's usual token renewal). */
export async function fetchApiImage(path: string, signal?: AbortSignal): Promise<Blob> {
  const response = await apiClient.get<Blob>(path, {
    baseURL: apiOrigin(),
    responseType: "blob",
    headers: { Accept: "image/jpeg, image/png, image/webp" },
    signal,
  });
  return response.data;
}
