import type { AdminUser } from "@/features/access-control/types";

import type { ShopOperatedBy, ShopOwnerSummary } from "./types";

export const operatedByLabels: Record<ShopOperatedBy, string> = {
  dharma: "Dharma",
  partner: "Partner",
};

const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: "medium" });
const dateTimeFormat = new Intl.DateTimeFormat(undefined, {
  dateStyle: "medium",
  timeStyle: "short",
});

export function formatDate(value: string): string {
  return dateFormat.format(new Date(value));
}

export function formatDateTime(value: string): string {
  return dateTimeFormat.format(new Date(value));
}

/** Name and masked phone, e.g. "Asha Patel (+91******3210)". The phone is masked by the server. */
export function describeUser(user: Pick<AdminUser, "displayName" | "maskedPhone">): string {
  return `${user.displayName ?? "Unnamed user"} (${user.maskedPhone})`;
}

/** The same for a shop's owner as the shop API reports them. */
export function describeOwner(
  owner: Pick<ShopOwnerSummary, "ownerDisplayName" | "ownerMaskedPhone">,
): string {
  const name = owner.ownerDisplayName ?? "Unnamed owner";
  return owner.ownerMaskedPhone ? `${name} (${owner.ownerMaskedPhone})` : name;
}

/** A shop's products within a sentence: "its 42 products", or just "its products" for none. */
export function describeProducts(count: number): string {
  if (count === 0) return "products";
  return count === 1 ? "1 product" : `${count} products`;
}

/** The products page showing only this shop's products. */
export function shopProductsPath(shopId: string): string {
  return `/catalog/products?shopId=${encodeURIComponent(shopId)}`;
}
