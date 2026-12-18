import { AxiosHeaders } from "axios";

import { apiClient } from "@/api/client";
import type { PagedResult } from "@/api/types";
import type { ProductScope } from "@/features/catalog/types";

import type {
  InventoryDetail,
  InventoryItem,
  InventoryMovement,
  MovementQuery,
  StockChangeResult,
  StockOperation,
  StockOperationPayload,
} from "./types";

/**
 * Inventory URL of a product. Administrators' routes name no shop (the server reads it from the
 * product). A shop owner's route names the shop of the scope, which only ever comes from the shops
 * the server lists as theirs; the server checks the ownership again on every request.
 */
export function inventoryUrl(scope: ProductScope, productId: string, suffix = ""): string {
  const base =
    scope.kind === "admin"
      ? "/admin/inventory"
      : `/partner/shops/${encodeURIComponent(scope.shopId)}/inventory`;
  return `${base}/${encodeURIComponent(productId)}${suffix}`;
}

/**
 * The concurrency token of a configured product. The server sends `ETag: "<version>"`; when the header
 * cannot be read (a cross-origin deployment only exposes the headers CORS lists), the body's
 * `version` is the same value by contract (doc 28 §19.9). A product without opening stock has neither.
 */
function concurrencyToken(item: InventoryItem, headers: unknown): string | null {
  if (item.version === null) return null;
  const header = AxiosHeaders.from(headers as AxiosHeaders).get("etag");
  return typeof header === "string" && header.length > 0 ? header : `"${item.version}"`;
}

/** Repository over the inventory endpoints: the reads, opening stock, receipts, adjustments and write-offs. */
export const inventoryApi = {
  async get(
    scope: ProductScope,
    productId: string,
    signal?: AbortSignal,
  ): Promise<InventoryDetail> {
    const response = await apiClient.get<InventoryItem>(inventoryUrl(scope, productId), {
      signal,
    });
    return { item: response.data, etag: concurrencyToken(response.data, response.headers) };
  },

  /** One page of the ledger, newest first, filtered and paged by the server. */
  async listMovements(
    scope: ProductScope,
    productId: string,
    query: MovementQuery,
    signal?: AbortSignal,
  ): Promise<PagedResult<InventoryMovement>> {
    const response = await apiClient.get<PagedResult<InventoryMovement>>(
      inventoryUrl(scope, productId, "/movements"),
      {
        params: {
          // Several types are sent comma-separated, which the server accepts (doc 28 §19.9).
          type: query.types.length > 0 ? query.types.join(",") : undefined,
          from: query.from || undefined,
          to: query.to || undefined,
          page: query.page,
          pageSize: query.pageSize,
        },
        signal,
      },
    );
    return response.data;
  },
  /**
   * Sends one stock change with its Idempotency-Key. None of the four operations (opening stock, receipt,
   * adjustment, write-off) takes If-Match: they add or remove units (doc 28 §10.1, §19.4–§19.7).
   * The caller owns the key: a repetition of the same logical request must send the same key and the
   * same body, which the server then answers with the first result. The new concurrency
   * token is the ETag header, or the body's version where the header cannot be read.
   */
  async sendStockChange<T extends StockOperation>(
    scope: ProductScope,
    productId: string,
    operation: T,
    payload: StockOperationPayload<T>,
    idempotencyKey: string,
  ): Promise<{ result: StockChangeResult; etag: string }> {
    const response = await apiClient.post<StockChangeResult>(
      inventoryUrl(scope, productId, `/${operation}`),
      payload,
      { headers: { "Idempotency-Key": idempotencyKey } },
    );
    const header = AxiosHeaders.from(response.headers as AxiosHeaders).get("etag");
    return {
      result: response.data,
      etag: typeof header === "string" && header.length > 0 ? header : `"${response.data.version}"`,
    };
  },
};
