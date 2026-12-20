# Checkpoint 1: design

No migration, no incompatible API change and no rule beyond C7-A and C7-B, so no approval stop is required.

## C7-A, empty cart

- The operation that takes the last line also sets `ShopId` to null, in the same transaction and under the same cart row lock: remove, clear, checkout.
- Add: if the cart's shop differs from the product's, the lines are read under the lock. No lines: the cart takes the product's shop. Any line: `409 cart_shop_conflict`, as before. Carts emptied before this change correct themselves this way.
- `GET /cart` answers `shopId: null` for an empty cart.
- Checkout of an empty cart without a shop answers `cart_empty`, as before.

## C7-B, changed price

- `cart_items.UnitPrice` is the **accepted** price. It is set when a line is created and after that only by an explicit acceptance. Quantity changes no longer touch it.
- New: `PUT /api/v1/cart/items/{itemId}/accepted-price`, body `{ "unitPrice": 120.00 }`. The price is the one the customer saw. Under the cart lock it must equal the catalogue price, otherwise `409 cart_price_changed` and nothing changes. Repeating it has no further effect, so it needs no key.
- `GET /cart` and every cart answer get new fields. Existing fields keep their meaning. The server calculates, with `decimal`; the app only displays.
  - Line: `priceChanged`, `currentUnitPrice`, `unitPriceDifference`, `currentSubtotal`
  - Cart: `hasPriceChanges`, `currentSubtotal`, `currentTotal`
- Checkout is unchanged except for the text of the refusal.

## Transactions, locks, concurrency

Lock order and registry stay as they are. Only the cart row is locked by cart changes. Product rows stay unlocked, as accepted for checkout: a price saved after the comparison has the same effect as an order placed a moment earlier, at the accepted price.

| Race | Outcome |
|---|---|
| Two changes of one cart, or a change and a checkout | One after the other, through the cart row |
| First products of two shops, no cart yet | The unique index picks one; the other starts again and gets `cart_shop_conflict` |
| Price change against acceptance | The acceptance stores exactly the price that was sent, or is refused |
| Price change against checkout | The order has the accepted price, or is refused |

## Files

Backend: `CartContracts.cs`, `OrderCheckout.cs`, `CartRevalidation.cs` (text), `EfCartChangeStore.cs`, `EfCartStore.cs`, `EfOrderCheckoutStore.cs`, `CartController.cs`.
Mobile: `src/api/cart.ts`, `src/features/cart/` (notice, error texts), `orderReview.ts`, screens `cart.tsx`, `order-review.tsx`.
Tests that state the old rules and must change with them: `AnEmptiedCart_StillBelongsToItsShop`, the statement list of remove and clear, and the price expected after a quantity change in `AProductChangedDuringTheWait_IsReadAgain`.

## Release and rollback

- **Do not run old and new customer API versions side by side.** The old version refuses every product for a cart without a shop.
- Rolling back the code needs one prepared statement, run by an operator after all new instances have stopped. The old version then creates the cart again:
  `DELETE c FROM carts c LEFT JOIN cart_items i ON i.CartId = c.Id WHERE c.ShopId IS NULL AND i.Id IS NULL;`
- An app version without the acceptance button can only remove the product and add it again.
