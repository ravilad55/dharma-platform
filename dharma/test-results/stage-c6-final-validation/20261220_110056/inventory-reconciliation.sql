-- Reconciliation of stock, ledger, reservations, orders and checkout keys.
-- Read-only: it reports differences and never corrects them (doc 28 §5.5, doc 28-B §12.2, doc 28-C §9.2 step 7).
--
-- Every query must return NO row. Each row it returns names one inconsistent record in `Detail`.
-- Orders from before reservations existed have none (decision B10). No query reports them for that.
-- The result is exact only while nothing is being changed, or inside one REPEATABLE READ transaction:
--   SET TRANSACTION ISOLATION LEVEL REPEATABLE READ; START TRANSACTION READ ONLY; <this file>; COMMIT;
-- MovementPhase: `OrderStockPhase` 1 = Reserved, 2 = Released or Dispatched. Order status: 1 Pending, 2 Confirmed,
-- 3 Processing, 4 ReadyForDelivery, 5 OutForDelivery, 6 Delivered, 7 Cancelled.

-- check 01: balance is not within 0 <= reserved <= on hand
SELECT '01' AS `Check`, CONCAT('product ', `ProductId`, ': on hand ', `OnHandQuantity`, ', reserved ', `ReservedQuantity`) AS `Detail`
FROM `inventory_items` WHERE `OnHandQuantity` < 0 OR `ReservedQuantity` < 0 OR `ReservedQuantity` > `OnHandQuantity`;

-- check 02: balance differs from the sum of the ledger, or the ledger has a gap
SELECT '02' AS `Check`, CONCAT('product ', i.`ProductId`) AS `Detail`
FROM `inventory_items` i LEFT JOIN `inventory_movements` m ON m.`ProductId` = i.`ProductId`
GROUP BY i.`ProductId`, i.`OnHandQuantity`, i.`ReservedQuantity`, i.`LastMovementNumber`
HAVING i.`OnHandQuantity` <> IFNULL(SUM(m.`OnHandDelta`), 0) OR i.`ReservedQuantity` <> IFNULL(SUM(m.`ReservedDelta`), 0)
    OR i.`LastMovementNumber` <> IFNULL(MAX(m.`MovementNumber`), 0) OR COUNT(m.`Id`) <> IFNULL(MAX(m.`MovementNumber`), 0);

-- check 03: a movement does not continue from the one before it
SELECT '03' AS `Check`, CONCAT('movement ', m.`Id`, ', number ', m.`MovementNumber`, ' of product ', m.`ProductId`) AS `Detail`
FROM `inventory_movements` m LEFT JOIN `inventory_movements` p ON p.`ProductId` = m.`ProductId` AND p.`MovementNumber` = m.`MovementNumber` - 1
WHERE m.`OnHandBefore` <> IFNULL(p.`OnHandAfter`, 0) OR m.`OnHandAfter` <> m.`OnHandBefore` + m.`OnHandDelta` OR m.`ReservedAfter` <> IFNULL(p.`ReservedAfter`, 0) + m.`ReservedDelta`;

-- check 04: reserved units differ from what open reservations hold
SELECT '04' AS `Check`, CONCAT('product ', i.`ProductId`, ': reserved ', i.`ReservedQuantity`, ', held ', IFNULL(h.`Held`, 0)) AS `Detail`
FROM `inventory_items` i LEFT JOIN (
    SELECT r.`ProductId`, SUM(r.`Quantity`) AS `Held` FROM `inventory_reservations` r
    WHERE NOT EXISTS (SELECT 1 FROM `inventory_movements` m WHERE m.`OrderId` = r.`OrderId` AND m.`ProductId` = r.`ProductId` AND m.`OrderStockPhase` = 2)
    GROUP BY r.`ProductId`) h ON h.`ProductId` = i.`ProductId`
WHERE i.`ReservedQuantity` <> IFNULL(h.`Held`, 0);

-- check 05: a reservation does not belong to a line of an existing order, with its product, quantity and shop
SELECT '05' AS `Check`, CONCAT('reservation of line ', r.`OrderItemId`) AS `Detail`
FROM `inventory_reservations` r LEFT JOIN `order_items` i ON i.`Id` = r.`OrderItemId` LEFT JOIN `orders` o ON o.`Id` = r.`OrderId` LEFT JOIN `products` p ON p.`Id` = r.`ProductId`
WHERE i.`Id` IS NULL OR o.`Id` IS NULL OR p.`Id` IS NULL OR i.`OrderId` <> r.`OrderId` OR i.`ProductId` <> r.`ProductId` OR i.`Quantity` <> r.`Quantity` OR p.`PoojaShopId` <> o.`ShopId`;

-- check 06: a reservation was not reserved exactly once, or was settled more than once, or with another quantity
SELECT '06' AS `Check`, CONCAT('reservation of line ', r.`OrderItemId`) AS `Detail`
FROM `inventory_reservations` r LEFT JOIN `inventory_movements` m ON m.`OrderId` = r.`OrderId` AND m.`ProductId` = r.`ProductId`
GROUP BY r.`OrderItemId`, r.`Quantity`
HAVING SUM(IFNULL(m.`OrderStockPhase`, 0) = 1) <> 1 OR SUM(IFNULL(m.`OrderStockPhase`, 0) = 2) > 1 OR SUM(m.`OrderQuantity` <> r.`Quantity`) > 0
    OR SUM(m.`ReservedDelta` <> IF(m.`OrderStockPhase` = 1, r.`Quantity`, -r.`Quantity`)) > 0 OR SUM(m.`OnHandDelta` <> IF(m.`Type` = 'Dispatched', -r.`Quantity`, 0)) > 0;

-- check 07: an order has only some of its lines reserved, or its lines ended differently
SELECT '07' AS `Check`, CONCAT('order ', r.`OrderId`) AS `Detail`
FROM `inventory_reservations` r LEFT JOIN `inventory_movements` m ON m.`OrderId` = r.`OrderId` AND m.`ProductId` = r.`ProductId` AND m.`OrderStockPhase` = 2
GROUP BY r.`OrderId`
HAVING COUNT(DISTINCT IFNULL(m.`Type`, '-')) > 1 OR COUNT(DISTINCT r.`OrderItemId`) <> (SELECT COUNT(*) FROM `order_items` i WHERE i.`OrderId` = r.`OrderId`);

-- check 08: the status of an order does not fit its stock, or a Pending order with stock has no deadline
SELECT DISTINCT '08' AS `Check`, CONCAT('order ', o.`Id`, ', status ', o.`Status`, ', stock ', IFNULL(m.`Type`, 'Held')) AS `Detail`
FROM `orders` o JOIN `inventory_reservations` r ON r.`OrderId` = o.`Id`
LEFT JOIN `inventory_movements` m ON m.`OrderId` = r.`OrderId` AND m.`ProductId` = r.`ProductId` AND m.`OrderStockPhase` = 2
WHERE IFNULL(m.`Type`, 'Held') <> CASE WHEN o.`Status` = 7 THEN 'Released' WHEN o.`Status` IN (5, 6) THEN 'Dispatched' ELSE 'Held' END
   OR (o.`Status` = 1 AND o.`ReservationExpiresAtUtc` IS NULL);

-- check 09: a movement without inventory, of another shop, or of an order without a reservation
SELECT '09' AS `Check`, CONCAT('movement ', m.`Id`, ', type ', m.`Type`) AS `Detail`
FROM `inventory_movements` m LEFT JOIN `inventory_items` i ON i.`ProductId` = m.`ProductId` LEFT JOIN `products` p ON p.`Id` = m.`ProductId` LEFT JOIN `orders` o ON o.`Id` = m.`OrderId`
WHERE i.`ProductId` IS NULL OR p.`Id` IS NULL OR p.`PoojaShopId` <> m.`ShopId` OR (m.`Type` IN ('Reserved', 'Released', 'Dispatched') AND m.`OrderId` IS NULL)
   OR (m.`OrderId` IS NOT NULL AND (o.`Id` IS NULL OR o.`ShopId` <> m.`ShopId`
       OR NOT EXISTS (SELECT 1 FROM `inventory_reservations` r WHERE r.`OrderId` = m.`OrderId` AND r.`ProductId` = m.`ProductId`)));

-- check 10: a stock count disagrees with its movement; without a difference it must have none
SELECT '10' AS `Check`, CONCAT('count ', c.`Id`, ': expected ', c.`ExpectedQuantity`, ', counted ', c.`CountedQuantity`) AS `Detail`
FROM `inventory_stock_counts` c LEFT JOIN `inventory_movements` m ON m.`Id` = c.`MovementId`
WHERE (c.`CountedQuantity` = c.`ExpectedQuantity`) <> (c.`MovementId` IS NULL)
   OR (c.`MovementId` IS NOT NULL AND (m.`Id` IS NULL OR m.`ProductId` <> c.`ProductId` OR m.`OnHandBefore` <> c.`ExpectedQuantity` OR m.`OnHandAfter` <> c.`CountedQuantity`));

-- check 11: an order has no history, or its last history row or action does not fit its status
SELECT '11' AS `Check`, CONCAT('order ', o.`Id`, ', status ', o.`Status`) AS `Detail`
FROM `orders` o
WHERE NOT EXISTS (SELECT 1 FROM `order_status_history` h WHERE h.`OrderId` = o.`Id` AND h.`ToStatus` = o.`Status`)
   OR EXISTS (SELECT 1 FROM `order_status_history` h WHERE h.`OrderId` = o.`Id` AND h.`FromStatus` = o.`Status`)
   OR EXISTS (SELECT 1 FROM `order_action_requests` a LEFT JOIN `order_status_history` h ON h.`Id` = a.`StatusHistoryId`
              WHERE a.`OrderId` = o.`Id` AND (a.`ResultVersion` > o.`Version` OR (a.`StatusHistoryId` IS NULL) <> (a.`FromStatus` = a.`ToStatus`)
                 OR (a.`StatusHistoryId` IS NOT NULL AND (h.`Id` IS NULL OR h.`OrderId` <> a.`OrderId` OR h.`ToStatus` <> a.`ToStatus`))
                 OR (a.`Operation` = 'expire' AND o.`Status` <> 7)));

-- check 12: an order with stock has no checkout key, or a key belongs to no order or to another customer's
SELECT '12' AS `Check`, CONCAT('order ', o.`Id`, ' has no checkout key') AS `Detail`
FROM `orders` o WHERE EXISTS (SELECT 1 FROM `inventory_reservations` r WHERE r.`OrderId` = o.`Id`) AND NOT EXISTS (SELECT 1 FROM `order_idempotency_records` k WHERE k.`OrderId` = o.`Id`)
UNION ALL
SELECT '12', CONCAT('checkout key record ', k.`Id`)
FROM `order_idempotency_records` k LEFT JOIN `orders` o ON o.`Id` = k.`OrderId` WHERE o.`Id` IS NULL OR o.`CustomerId` <> k.`CustomerId`;

-- check 13: a stock change or count by staff has no successful audit event
SELECT '13' AS `Check`, CONCAT('movement ', m.`Id`, ', type ', m.`Type`) AS `Detail`
FROM `inventory_movements` m WHERE m.`ActorType` IN ('Admin', 'Partner')
  AND NOT EXISTS (SELECT 1 FROM `admin_audit_events` a WHERE a.`CorrelationId` = m.`CorrelationId` AND a.`ActorUserId` = m.`ActorUserId` AND a.`Outcome` = 'Succeeded')
UNION ALL
SELECT '13', CONCAT('count ', c.`Id`)
FROM `inventory_stock_counts` c
WHERE NOT EXISTS (SELECT 1 FROM `admin_audit_events` a WHERE a.`CorrelationId` = c.`CorrelationId` AND a.`ActorUserId` = c.`ActorUserId` AND a.`Outcome` = 'Succeeded');
