# Checkpoint 0: audit, 2026-12-20

| Check | Result |
|---|---|
| Branch, HEAD | `feature/admin-panel-project`, `794ea479913c39b1c20568188160d1fef421401c`, as expected |
| Working tree | 0 staged, 2 stashes, 215 changed or new files, exactly the list that stage C6 left |
| Test MySQL | 127.0.0.1:3307, 8.4.11, UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e` |
| Test Redis | 127.0.0.1:6380, container `dharma-test-redis-1` |
| Deferred resources | `dharma_it_devcopy_20261216_153521` and three `dharma_rt_*` accounts present |
| Earlier evidence | Hashed in `sha256-before.txt`, compared again at the end |

## Findings in the code

1. `carts.ShopId` is nullable already. `cart_items.UnitPrice` already holds the price that the customer had when the line was added. No migration is needed.
2. Remove, clear and checkout leave `ShopId` as it was. An add compares the product's shop with it, so a cart that lost its shop would refuse every product. Emptying and adding must therefore change together.
3. **Quantity changes accept a new price silently.** Adding more of a product and changing its quantity both copy the catalogue price into the line. This contradicts C7-B rule 4.
4. `GET /cart` shows only the stored price. The customer cannot see the new one.
5. Checkout compares both prices after it has locked the cart, in the transaction that creates the order, and refuses with `409 cart_price_changed`. The order takes the price that passed this comparison.
6. Replay looks up the key before anything else, so neither change can affect it.
