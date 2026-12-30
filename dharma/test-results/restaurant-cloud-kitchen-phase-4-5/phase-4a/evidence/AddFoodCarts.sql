-- dharma-migrate script
-- from: 20261227151044_AddFoodOutletServiceAreas
-- to:   20261228071250_AddFoodCarts

START TRANSACTION;

CREATE TABLE `food_carts` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `CustomerId` char(36) COLLATE ascii_general_ci NOT NULL,
    `OutletId` char(36) COLLATE ascii_general_ci NULL,
    `Version` bigint NOT NULL DEFAULT 1,
    `LastActivityAtUtc` datetime(6) NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_food_carts` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_food_carts_version` CHECK (`Version` >= 1),
    CONSTRAINT `FK_food_carts_food_outlets_OutletId` FOREIGN KEY (`OutletId`) REFERENCES `food_outlets` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_carts_users_CustomerId` FOREIGN KEY (`CustomerId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_cart_items` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `CartId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ItemId` char(36) COLLATE ascii_general_ci NOT NULL,
    `VariantId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ChoiceKey` char(64) CHARACTER SET utf8mb4 NOT NULL,
    `Quantity` int NOT NULL,
    `AddedUnitPriceMinor` bigint NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_food_cart_items` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_food_cart_items_price` CHECK (`AddedUnitPriceMinor` >= 1),
    CONSTRAINT `CK_food_cart_items_quantity` CHECK (`Quantity` BETWEEN 1 AND 99),
    CONSTRAINT `FK_food_cart_items_food_carts_CartId` FOREIGN KEY (`CartId`) REFERENCES `food_carts` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_food_cart_items_food_item_variants_VariantId` FOREIGN KEY (`VariantId`) REFERENCES `food_item_variants` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_cart_items_food_menu_items_ItemId` FOREIGN KEY (`ItemId`) REFERENCES `food_menu_items` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_cart_item_addons` (
    `CartItemId` char(36) COLLATE ascii_general_ci NOT NULL,
    `AddOnId` char(36) COLLATE ascii_general_ci NOT NULL,
    CONSTRAINT `PK_food_cart_item_addons` PRIMARY KEY (`CartItemId`, `AddOnId`),
    CONSTRAINT `FK_food_cart_item_addons_food_addons_AddOnId` FOREIGN KEY (`AddOnId`) REFERENCES `food_addons` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_cart_item_addons_food_cart_items_CartItemId` FOREIGN KEY (`CartItemId`) REFERENCES `food_cart_items` (`Id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_food_cart_item_addons_AddOnId` ON `food_cart_item_addons` (`AddOnId`);

CREATE UNIQUE INDEX `IX_food_cart_items_CartId_ChoiceKey` ON `food_cart_items` (`CartId`, `ChoiceKey`);

CREATE INDEX `IX_food_cart_items_ItemId` ON `food_cart_items` (`ItemId`);

CREATE INDEX `IX_food_cart_items_VariantId` ON `food_cart_items` (`VariantId`);

CREATE UNIQUE INDEX `IX_food_carts_CustomerId` ON `food_carts` (`CustomerId`);

CREATE INDEX `IX_food_carts_OutletId` ON `food_carts` (`OutletId`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261228071250_AddFoodCarts', '8.0.20');

COMMIT;

