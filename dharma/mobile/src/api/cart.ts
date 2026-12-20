import api from "./client";

export type CartItem = {
  id: string;
  productId: string;
  name: string;
  imageUrl?: string | null;
  quantity: number;
  /** The price that the customer has accepted. Only this price is ever charged. */
  unitPrice: number;
  subtotal: number;
  available: boolean;
  /** The catalogue has another price now. The server refuses the order until the customer accepts it. */
  priceChanged: boolean;
  currentUnitPrice: number;
  /** Per unit; negative if the product became cheaper. */
  unitPriceDifference: number;
  currentSubtotal: number;
};

export type Cart = {
  id: string;
  shopId?: string | null;
  shopName?: string | null;
  currency: string;
  items: CartItem[];
  subtotal: number;
  deliveryCharge: number;
  serviceCharge: number;
  total: number;
  itemCount: number;
  hasPriceChanges: boolean;
  /** At the prices in the catalogue. */
  currentSubtotal: number;
  currentTotal: number;
};

export async function getCart(): Promise<Cart> {
  return (await api.get<Cart>("/cart")).data;
}

export async function addCartItem(productId: string, quantity = 1): Promise<Cart> {
  return (await api.post<Cart>("/cart/items", { productId, quantity })).data;
}

export async function updateCartItem(itemId: string, quantity: number): Promise<Cart> {
  return (await api.put<Cart>(`/cart/items/${itemId}`, { quantity })).data;
}

/** Agrees to a changed price. The server refuses any other price than the one in the catalogue. */
export async function acceptCartItemPrice(itemId: string, unitPrice: number): Promise<Cart> {
  return (await api.put<Cart>(`/cart/items/${itemId}/accepted-price`, { unitPrice })).data;
}

export async function removeCartItem(itemId: string): Promise<Cart> {
  return (await api.delete<Cart>(`/cart/items/${itemId}`)).data;
}

export async function clearCart(): Promise<Cart> {
  return (await api.delete<Cart>("/cart")).data;
}
