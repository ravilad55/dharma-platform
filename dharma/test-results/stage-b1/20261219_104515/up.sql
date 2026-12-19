START TRANSACTION;

DROP TEMPORARY TABLE IF EXISTS `stage_b_guard`;

CREATE TEMPORARY TABLE `stage_b_guard` (`Found` bigint NOT NULL, CONSTRAINT `Refused_unexplained_reserved_stock` CHECK (`Found` = 0));

INSERT INTO `stage_b_guard` SELECT (SELECT COUNT(*) FROM `inventory_movements` WHERE `ReservedDelta` <> 0 OR `ReservedAfter` <> 0) + (SELECT COUNT(*) FROM `inventory_items` WHERE `ReservedQuantity` <> 0);

DROP TEMPORARY TABLE `stage_b_guard`;

ALTER TABLE `order_status_history` DROP FOREIGN KEY `FK_order_status_history_orders_OrderId`;

ALTER TABLE `order_status_history` ADD CONSTRAINT `FK_order_status_history_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `orders` (`Id`) ON DELETE RESTRICT;

ALTER TABLE `order_items` ADD CONSTRAINT `AK_order_items_Id_OrderId_ProductId_Quantity` UNIQUE (`Id`, `OrderId`, `ProductId`, `Quantity`);

ALTER TABLE `orders` ADD `ReservationExpiresAtUtc` datetime(6) NULL;

ALTER TABLE `orders` ADD CONSTRAINT `CK_orders_reservation_deadline` CHECK (`ReservationExpiresAtUtc` IS NULL OR `Status` = 1);

CREATE INDEX `IX_orders_ReservationExpiresAtUtc` ON `orders` (`ReservationExpiresAtUtc`);

CREATE TABLE `inventory_reservations` (
    `OrderItemId` char(36) COLLATE ascii_general_ci NOT NULL,
    `OrderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ProductId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Quantity` int NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_inventory_reservations` PRIMARY KEY (`OrderItemId`),
    CONSTRAINT `AK_inventory_reservations_OrderId_ProductId_Quantity` UNIQUE (`OrderId`, `ProductId`, `Quantity`),
    CONSTRAINT `CK_inventory_reservations_quantity` CHECK (`Quantity` > 0),
    CONSTRAINT `FK_inventory_reservations_inventory_items_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `inventory_items` (`ProductId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_inventory_reservations_order_items_Line` FOREIGN KEY (`OrderItemId`, `OrderId`, `ProductId`, `Quantity`) REFERENCES `order_items` (`Id`, `OrderId`, `ProductId`, `Quantity`) ON DELETE RESTRICT,
    CONSTRAINT `FK_inventory_reservations_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `orders` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE UNIQUE INDEX `IX_inventory_reservations_OrderId_ProductId` ON `inventory_reservations` (`OrderId`, `ProductId`);

CREATE UNIQUE INDEX `IX_inventory_reservations_Line` ON `inventory_reservations` (`OrderItemId`, `OrderId`, `ProductId`, `Quantity`);

CREATE INDEX `IX_inventory_reservations_ProductId` ON `inventory_reservations` (`ProductId`);

ALTER TABLE `inventory_movements` ADD `OrderId` char(36) COLLATE ascii_general_ci NULL;

ALTER TABLE `inventory_movements` ADD `OrderQuantity` int NULL;

ALTER TABLE `inventory_movements` ADD `OrderStockPhase` tinyint AS (CASE WHEN CAST(`Type` AS BINARY) = 'Reserved' THEN 1 WHEN CAST(`Type` AS BINARY) IN ('Released', 'Dispatched') THEN 2 END) STORED NULL;

CREATE UNIQUE INDEX `IX_inventory_movements_OrderId_ProductId_OrderStockPhase` ON `inventory_movements` (`OrderId`, `ProductId`, `OrderStockPhase`);

CREATE INDEX `IX_inventory_movements_OrderId_ProductId_OrderQuantity` ON `inventory_movements` (`OrderId`, `ProductId`, `OrderQuantity`);

ALTER TABLE `inventory_movements` ADD CONSTRAINT `FK_inventory_movements_inventory_reservations_Order` FOREIGN KEY (`OrderId`, `ProductId`, `OrderQuantity`) REFERENCES `inventory_reservations` (`OrderId`, `ProductId`, `Quantity`) ON DELETE RESTRICT;

ALTER TABLE `inventory_movements` ADD CONSTRAINT `CK_inventory_movements_order_stock` CHECK ((CASE WHEN CAST(`Type` AS BINARY) = 'Reserved' THEN `OrderId` IS NOT NULL AND `OrderQuantity` IS NOT NULL AND `OrderQuantity` > 0 AND `OnHandDelta` = 0 AND `ReservedDelta` = `OrderQuantity` WHEN CAST(`Type` AS BINARY) = 'Released' THEN `OrderId` IS NOT NULL AND `OrderQuantity` IS NOT NULL AND `OrderQuantity` > 0 AND `OnHandDelta` = 0 AND `ReservedDelta` = -`OrderQuantity` WHEN CAST(`Type` AS BINARY) = 'Dispatched' THEN `OrderId` IS NOT NULL AND `OrderQuantity` IS NOT NULL AND `OrderQuantity` > 0 AND `OnHandDelta` = -`OrderQuantity` AND `ReservedDelta` = -`OrderQuantity` ELSE `OrderId` IS NULL AND `OrderQuantity` IS NULL AND `ReservedDelta` = 0 END) IS TRUE);

ALTER TABLE `order_action_requests` DROP CONSTRAINT `CK_order_action_requests_operation`;

ALTER TABLE `order_action_requests` ADD CONSTRAINT `CK_order_action_requests_operation` CHECK (CAST(`Operation` AS BINARY) IN ('confirm', 'start_processing', 'ready', 'dispatch', 'cancel', 'expire') AND (CAST(`Operation` AS BINARY) <> 'expire' OR CAST(`ActorType` AS BINARY) = 'System'));

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261219050736_AddInventoryReservations', '8.0.20');

COMMIT;

