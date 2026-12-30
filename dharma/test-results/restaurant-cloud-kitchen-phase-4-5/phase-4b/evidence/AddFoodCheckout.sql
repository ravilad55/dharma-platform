-- dharma-migrate script
-- from: 20261228071250_AddFoodCarts
-- to:   20261228093727_AddFoodCheckout

START TRANSACTION;

ALTER TABLE `food_outlets` ADD `CollectionInstructions` varchar(300) CHARACTER SET utf8mb4 NULL;

ALTER TABLE `food_outlets` ADD `DeliveryFeeMinor` bigint NOT NULL DEFAULT 0;

ALTER TABLE `food_outlets` ADD `MinimumOrderMinor` bigint NOT NULL DEFAULT 0;

CREATE TABLE `food_quotes` (
    `CustomerId` char(36) COLLATE ascii_general_ci NOT NULL,
    `QuoteId` char(36) COLLATE ascii_general_ci NOT NULL,
    `OutletId` char(36) COLLATE ascii_general_ci NOT NULL,
    `CartVersion` bigint NOT NULL,
    `Fulfilment` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `AddressId` char(36) COLLATE ascii_general_ci NULL,
    `ItemsMinor` bigint NOT NULL,
    `DeliveryFeeMinor` bigint NOT NULL,
    `AddedTaxMinor` bigint NOT NULL,
    `TotalMinor` bigint NOT NULL,
    `PreviousTotalMinor` bigint NULL,
    `NeedsConfirmation` tinyint(1) NOT NULL,
    `ConfirmedAtUtc` datetime(6) NULL,
    `Fingerprint` char(64) CHARACTER SET utf8mb4 NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `ExpiresAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_food_quotes` PRIMARY KEY (`CustomerId`),
    CONSTRAINT `CK_food_quotes_amounts` CHECK (`ItemsMinor` >= 1 AND `DeliveryFeeMinor` >= 0 AND `AddedTaxMinor` >= 0 AND `TotalMinor` = `ItemsMinor` + `DeliveryFeeMinor` + `AddedTaxMinor`),
    CONSTRAINT `CK_food_quotes_fulfilment` CHECK (CAST(`Fulfilment` AS BINARY) IN ('Takeaway', 'Delivery') AND (CAST(`Fulfilment` AS BINARY) = 'Delivery') = (`AddressId` IS NOT NULL)),
    CONSTRAINT `CK_food_quotes_times` CHECK (`ExpiresAtUtc` > `CreatedAtUtc`),
    CONSTRAINT `FK_food_quotes_food_outlets_OutletId` FOREIGN KEY (`OutletId`) REFERENCES `food_outlets` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_quotes_users_CustomerId` FOREIGN KEY (`CustomerId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

ALTER TABLE `food_outlets` ADD CONSTRAINT `CK_food_outlets_order_terms` CHECK (`MinimumOrderMinor` BETWEEN 0 AND 1000000 AND `DeliveryFeeMinor` BETWEEN 0 AND 100000);

CREATE INDEX `IX_food_quotes_OutletId` ON `food_quotes` (`OutletId`);

CREATE UNIQUE INDEX `IX_food_quotes_QuoteId` ON `food_quotes` (`QuoteId`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261228093727_AddFoodCheckout', '8.0.20');

COMMIT;

