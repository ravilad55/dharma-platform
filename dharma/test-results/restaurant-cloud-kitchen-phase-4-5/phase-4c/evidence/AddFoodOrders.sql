-- dharma-migrate script
-- from: 20261228093727_AddFoodCheckout
-- to:   20261228142113_AddFoodOrders

START TRANSACTION;

ALTER TABLE `food_quotes` ADD `ConsumedAtUtc` datetime(6) NULL;

CREATE TABLE `food_orders` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `Reference` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `CustomerId` char(36) COLLATE ascii_general_ci NOT NULL,
    `BusinessId` char(36) COLLATE ascii_general_ci NOT NULL,
    `OutletId` char(36) COLLATE ascii_general_ci NOT NULL,
    `OutletName` varchar(200) CHARACTER SET utf8mb4 NOT NULL,
    `OutletKind` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `QuoteId` char(36) COLLATE ascii_general_ci NOT NULL,
    `CartVersion` bigint NOT NULL,
    `Fulfilment` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Status` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `PaymentMethod` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `PaymentStatus` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Currency` char(3) CHARACTER SET utf8mb4 NOT NULL,
    `ItemsMinor` bigint NOT NULL,
    `AddOnsMinor` bigint NOT NULL,
    `DeliveryFeeMinor` bigint NOT NULL,
    `TaxMode` varchar(50) CHARACTER SET utf8mb4 NOT NULL,
    `AddedTaxMinor` bigint NOT NULL,
    `TaxComponents` json NULL,
    `TotalMinor` bigint NOT NULL,
    `CollectionLine1` varchar(300) CHARACTER SET utf8mb4 NULL,
    `CollectionLine2` varchar(300) CHARACTER SET utf8mb4 NULL,
    `CollectionPostalCode` varchar(20) CHARACTER SET utf8mb4 NULL,
    `CollectionInstructions` varchar(300) CHARACTER SET utf8mb4 NULL,
    `IdempotencyKey` varchar(250) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
    `Version` bigint NOT NULL DEFAULT 1,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_food_orders` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_food_orders_amounts` CHECK (`ItemsMinor` >= 1 AND `AddOnsMinor` >= 0 AND `AddOnsMinor` < `ItemsMinor` AND `DeliveryFeeMinor` >= 0 AND `AddedTaxMinor` >= 0 AND `TotalMinor` = `ItemsMinor` + `DeliveryFeeMinor` + `AddedTaxMinor` AND (CAST(`Fulfilment` AS BINARY) = 'Delivery' OR `DeliveryFeeMinor` = 0) AND CAST(`Currency` AS BINARY) = 'INR'),
    CONSTRAINT `CK_food_orders_codes` CHECK (CAST(`OutletKind` AS BINARY) IN ('Restaurant', 'CloudKitchen') AND CAST(`Fulfilment` AS BINARY) IN ('Takeaway', 'Delivery') AND CAST(`Status` AS BINARY) IN ('PendingPayment', 'Placed') AND CAST(`PaymentMethod` AS BINARY) IN ('Cod', 'Online') AND CAST(`PaymentStatus` AS BINARY) = 'Pending'),
    CONSTRAINT `CK_food_orders_collection` CHECK ((CAST(`Fulfilment` AS BINARY) = 'Takeaway' OR (`CollectionLine1` IS NULL AND `CollectionInstructions` IS NULL)) AND (CAST(`OutletKind` AS BINARY) = 'Restaurant' OR `CollectionLine1` IS NULL) AND (`CollectionLine1` IS NULL) = (`CollectionPostalCode` IS NULL) AND (`CollectionLine1` IS NOT NULL OR `CollectionLine2` IS NULL)),
    CONSTRAINT `CK_food_orders_payment` CHECK ((CAST(`Status` AS BINARY) = 'PendingPayment') = (CAST(`PaymentMethod` AS BINARY) = 'Online' AND CAST(`PaymentStatus` AS BINARY) = 'Pending')),
    CONSTRAINT `CK_food_orders_version` CHECK (`Version` >= 1),
    CONSTRAINT `FK_food_orders_food_outlets_OutletId_BusinessId` FOREIGN KEY (`OutletId`, `BusinessId`) REFERENCES `food_outlets` (`Id`, `OrganizationId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_orders_users_CustomerId` FOREIGN KEY (`CustomerId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_order_contacts` (
    `OrderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ContactName` varchar(200) CHARACTER SET utf8mb4 NULL,
    `ContactPhone` varchar(32) CHARACTER SET utf8mb4 NOT NULL,
    `AddressLine1` varchar(300) CHARACTER SET utf8mb4 NULL,
    `AddressLine2` varchar(300) CHARACTER SET utf8mb4 NULL,
    `City` varchar(100) CHARACTER SET utf8mb4 NULL,
    `State` varchar(100) CHARACTER SET utf8mb4 NULL,
    `PostalCode` varchar(20) CHARACTER SET utf8mb4 NULL,
    `Country` varchar(2) CHARACTER SET utf8mb4 NULL,
    CONSTRAINT `PK_food_order_contacts` PRIMARY KEY (`OrderId`),
    CONSTRAINT `CK_food_order_contacts_address` CHECK ((`AddressLine1` IS NULL AND `AddressLine2` IS NULL AND `City` IS NULL AND `State` IS NULL AND `PostalCode` IS NULL AND `Country` IS NULL) OR (`ContactName` IS NOT NULL AND `AddressLine1` IS NOT NULL AND `City` IS NOT NULL AND `State` IS NOT NULL AND `PostalCode` IS NOT NULL AND `Country` IS NOT NULL)),
    CONSTRAINT `FK_food_order_contacts_food_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `food_orders` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_order_events` (
    `OrderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Sequence` int NOT NULL,
    `FromStatus` varchar(20) CHARACTER SET utf8mb4 NULL,
    `ToStatus` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `ActorType` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `ActorUserId` char(36) COLLATE ascii_general_ci NULL,
    `Reason` varchar(500) CHARACTER SET utf8mb4 NULL,
    `CorrelationId` varchar(128) CHARACTER SET utf8mb4 NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_food_order_events` PRIMARY KEY (`OrderId`, `Sequence`),
    CONSTRAINT `CK_food_order_events_codes` CHECK ((`FromStatus` IS NULL OR CAST(`FromStatus` AS BINARY) IN ('PendingPayment', 'Placed')) AND CAST(`ToStatus` AS BINARY) IN ('PendingPayment', 'Placed') AND CAST(`ActorType` AS BINARY) = 'Customer' AND `ActorUserId` IS NOT NULL),
    CONSTRAINT `CK_food_order_events_sequence` CHECK (`Sequence` >= 1 AND (`Sequence` = 1) = (`FromStatus` IS NULL)),
    CONSTRAINT `FK_food_order_events_food_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `food_orders` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_order_events_users_ActorUserId` FOREIGN KEY (`ActorUserId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_order_items` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OrderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Position` int NOT NULL,
    `ItemId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ItemName` varchar(150) CHARACTER SET utf8mb4 NOT NULL,
    `VariantId` char(36) COLLATE ascii_general_ci NOT NULL,
    `SizeName` varchar(50) CHARACTER SET utf8mb4 NULL,
    `Quantity` int NOT NULL,
    `BasePriceMinor` bigint NOT NULL,
    `AddOnsMinor` bigint NOT NULL,
    `UnitPriceMinor` bigint NOT NULL,
    `LineTotalMinor` bigint NOT NULL,
    CONSTRAINT `PK_food_order_items` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_food_order_items_amounts` CHECK (`BasePriceMinor` >= 1 AND `AddOnsMinor` >= 0 AND `UnitPriceMinor` = `BasePriceMinor` + `AddOnsMinor` AND `LineTotalMinor` = `UnitPriceMinor` * `Quantity`),
    CONSTRAINT `CK_food_order_items_quantity` CHECK (`Quantity` BETWEEN 1 AND 99 AND `Position` >= 1),
    CONSTRAINT `FK_food_order_items_food_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `food_orders` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_order_item_addons` (
    `OrderItemId` char(36) COLLATE ascii_general_ci NOT NULL,
    `AddOnId` char(36) COLLATE ascii_general_ci NOT NULL,
    `AddOnName` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `GroupId` char(36) COLLATE ascii_general_ci NOT NULL,
    `GroupName` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `Quantity` int NOT NULL,
    `PriceMinor` bigint NOT NULL,
    `TotalMinor` bigint NOT NULL,
    CONSTRAINT `PK_food_order_item_addons` PRIMARY KEY (`OrderItemId`, `AddOnId`),
    CONSTRAINT `CK_food_order_item_addons_amounts` CHECK (`Quantity` BETWEEN 1 AND 99 AND `PriceMinor` >= 0 AND `TotalMinor` = `PriceMinor` * `Quantity`),
    CONSTRAINT `FK_food_order_item_addons_food_order_items_OrderItemId` FOREIGN KEY (`OrderItemId`) REFERENCES `food_order_items` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_food_order_events_ActorUserId` ON `food_order_events` (`ActorUserId`);

CREATE UNIQUE INDEX `IX_food_order_items_OrderId_Position` ON `food_order_items` (`OrderId`, `Position`);

CREATE UNIQUE INDEX `IX_food_orders_CustomerId_IdempotencyKey` ON `food_orders` (`CustomerId`, `IdempotencyKey`);

CREATE INDEX `IX_food_orders_OutletId_BusinessId` ON `food_orders` (`OutletId`, `BusinessId`);

CREATE UNIQUE INDEX `IX_food_orders_QuoteId` ON `food_orders` (`QuoteId`);

CREATE UNIQUE INDEX `IX_food_orders_Reference` ON `food_orders` (`Reference`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261228142113_AddFoodOrders', '8.0.20');

COMMIT;

