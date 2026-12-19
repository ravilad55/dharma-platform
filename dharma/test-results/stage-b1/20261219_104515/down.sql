START TRANSACTION;

DROP TEMPORARY TABLE IF EXISTS `stage_b_guard`;

CREATE TEMPORARY TABLE `stage_b_guard` (`Found` bigint NOT NULL, CONSTRAINT `Refused_order_stock_history_exists` CHECK (`Found` = 0));

INSERT INTO `stage_b_guard` SELECT (SELECT COUNT(*) FROM `inventory_reservations`) + (SELECT COUNT(*) FROM `inventory_movements` WHERE `OrderId` IS NOT NULL OR `OrderStockPhase` IS NOT NULL) + (SELECT COUNT(*) FROM `orders` WHERE `ReservationExpiresAtUtc` IS NOT NULL) + (SELECT COUNT(*) FROM `order_action_requests` WHERE `Operation` IN ('dispatch', 'expire'));

DROP TEMPORARY TABLE `stage_b_guard`;

ALTER TABLE `order_action_requests` DROP CONSTRAINT `CK_order_action_requests_operation`;

ALTER TABLE `order_action_requests` ADD CONSTRAINT `CK_order_action_requests_operation` CHECK (CAST(`Operation` AS BINARY) IN ('confirm', 'start_processing', 'ready', 'cancel'));

ALTER TABLE `inventory_movements` DROP CONSTRAINT `CK_inventory_movements_order_stock`;

ALTER TABLE `inventory_movements` DROP FOREIGN KEY `FK_inventory_movements_inventory_reservations_Order`;

ALTER TABLE `inventory_movements` DROP INDEX `IX_inventory_movements_OrderId_ProductId_OrderQuantity`;

ALTER TABLE `inventory_movements` DROP INDEX `IX_inventory_movements_OrderId_ProductId_OrderStockPhase`;

ALTER TABLE `inventory_movements` DROP COLUMN `OrderStockPhase`;

ALTER TABLE `inventory_movements` DROP COLUMN `OrderQuantity`;

ALTER TABLE `inventory_movements` DROP COLUMN `OrderId`;

DROP TABLE `inventory_reservations`;

ALTER TABLE `orders` DROP INDEX `IX_orders_ReservationExpiresAtUtc`;

ALTER TABLE `orders` DROP CONSTRAINT `CK_orders_reservation_deadline`;

ALTER TABLE `orders` DROP COLUMN `ReservationExpiresAtUtc`;

ALTER TABLE `order_items` DROP KEY `AK_order_items_Id_OrderId_ProductId_Quantity`;

ALTER TABLE `order_status_history` DROP FOREIGN KEY `FK_order_status_history_orders_OrderId`;

ALTER TABLE `order_status_history` ADD CONSTRAINT `FK_order_status_history_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `orders` (`Id`) ON DELETE CASCADE;

DELETE FROM `__EFMigrationsHistory`
WHERE `MigrationId` = '20261219050736_AddInventoryReservations';

COMMIT;

