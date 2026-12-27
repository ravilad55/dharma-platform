START TRANSACTION;

CREATE TABLE `food_outlet_service_areas` (
    `OutletId` char(36) COLLATE ascii_general_ci NOT NULL,
    `PostalCode` varchar(6) CHARACTER SET utf8mb4 NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `CreatedByUserId` char(36) COLLATE ascii_general_ci NOT NULL,
    CONSTRAINT `PK_food_outlet_service_areas` PRIMARY KEY (`OutletId`, `PostalCode`),
    CONSTRAINT `CK_food_outlet_service_areas_postal_code` CHECK (REGEXP_LIKE(`PostalCode`, '^[1-9][0-9]{5}$')),
    CONSTRAINT `FK_food_outlet_service_areas_food_outlets_OutletId` FOREIGN KEY (`OutletId`) REFERENCES `food_outlets` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_outlet_service_areas_users_CreatedByUserId` FOREIGN KEY (`CreatedByUserId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_food_outlet_service_areas_CreatedByUserId` ON `food_outlet_service_areas` (`CreatedByUserId`);

CREATE INDEX `IX_food_outlet_service_areas_PostalCode_OutletId` ON `food_outlet_service_areas` (`PostalCode`, `OutletId`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261227151044_AddFoodOutletServiceAreas', '8.0.20');

COMMIT;

