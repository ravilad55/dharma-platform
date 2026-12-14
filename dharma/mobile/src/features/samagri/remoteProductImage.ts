import { getApiBaseUrl } from "../../api/config";

/**
 * Network URI for a product's `imageUrl`, or undefined when it is not loadable over the network.
 * - Uploaded images come as API paths (`/api/v1/products/{id}/image?v=…`): they are served by the
 *   same API the app talks to, so they are resolved against its origin.
 * - Absolute http(s) URLs are used as they are.
 * - Anything else (bundled seed references such as `catalog/…`) is left to the bundled images.
 */
export function resolveRemoteProductImageUri(imageReference?: string | null, apiBaseUrl: string = getApiBaseUrl()): string | undefined {
  if (!imageReference) return undefined;
  if (/^https?:\/\//i.test(imageReference)) return imageReference;
  if (imageReference.startsWith("/api/")) {
    const origin = /^(https?:\/\/[^/]+)/i.exec(apiBaseUrl)?.[1];
    return origin ? `${origin}${imageReference}` : undefined;
  }
  return undefined;
}
