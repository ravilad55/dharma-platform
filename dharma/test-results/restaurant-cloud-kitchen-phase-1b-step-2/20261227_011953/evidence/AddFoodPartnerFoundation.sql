-- dharma-migrate script
-- from: 20261222053057_AddAdminPasswordCredentials
-- to:   20261226185543_AddFoodPartnerFoundation

START TRANSACTION;

CREATE TABLE `partner_organizations` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `LegalName` varchar(200) CHARACTER SET utf8mb4 NOT NULL,
    `DisplayName` varchar(200) CHARACTER SET utf8mb4 NOT NULL,
    `Version` bigint NOT NULL DEFAULT 1,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_partner_organizations` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_partner_organizations_version` CHECK (`Version` >= 1)
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_businesses` (
    `OrganizationId` char(36) COLLATE ascii_general_ci NOT NULL,
    `PreviousOrganizationId` char(36) COLLATE ascii_general_ci NULL,
    `Status` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Gstin` varchar(15) CHARACTER SET utf8mb4 NULL,
    `ContactPhone` varchar(32) CHARACTER SET utf8mb4 NOT NULL,
    `ContactEmail` varchar(254) CHARACTER SET utf8mb4 NULL,
    `RejectedAtUtc` datetime(6) NULL,
    `RejectedByUserId` char(36) COLLATE ascii_general_ci NULL,
    `RejectionReasonCode` varchar(50) CHARACTER SET utf8mb4 NULL,
    `RejectionNote` varchar(500) CHARACTER SET utf8mb4 NULL,
    `ArchivedAtUtc` datetime(6) NULL,
    `ArchivedByUserId` char(36) COLLATE ascii_general_ci NULL,
    `ArchiveReasonCode` varchar(50) CHARACTER SET utf8mb4 NULL,
    `ArchiveNote` varchar(500) CHARACTER SET utf8mb4 NULL,
    `Version` bigint NOT NULL DEFAULT 1,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_food_businesses` PRIMARY KEY (`OrganizationId`),
    CONSTRAINT `CK_food_businesses_archive` CHECK ((`ArchivedAtUtc` IS NULL) = (`ArchivedByUserId` IS NULL) AND (`ArchivedAtUtc` IS NULL) = (`ArchiveReasonCode` IS NULL)),
    CONSTRAINT `CK_food_businesses_archive_note` CHECK ((`ArchiveNote` IS NULL OR (`ArchiveReasonCode` IS NOT NULL AND TRIM(`ArchiveNote`) <> '')) AND (`ArchiveReasonCode` IS NULL OR `ArchiveReasonCode` <> 'other' OR `ArchiveNote` IS NOT NULL)),
    CONSTRAINT `CK_food_businesses_archive_status` CHECK (`ArchivedAtUtc` IS NULL OR CAST(`Status` AS BINARY) <> 'Approved'),
    CONSTRAINT `CK_food_businesses_previous` CHECK (`PreviousOrganizationId` IS NULL OR `PreviousOrganizationId` <> `OrganizationId`),
    CONSTRAINT `CK_food_businesses_rejected` CHECK ((CAST(`Status` AS BINARY) = 'Rejected') = (`RejectedAtUtc` IS NOT NULL)),
    CONSTRAINT `CK_food_businesses_rejection` CHECK ((`RejectedAtUtc` IS NULL) = (`RejectedByUserId` IS NULL) AND (`RejectedAtUtc` IS NULL) = (`RejectionReasonCode` IS NULL)),
    CONSTRAINT `CK_food_businesses_rejection_note` CHECK ((`RejectionNote` IS NULL OR (`RejectionReasonCode` IS NOT NULL AND TRIM(`RejectionNote`) <> '')) AND (`RejectionReasonCode` IS NULL OR `RejectionReasonCode` <> 'other' OR `RejectionNote` IS NOT NULL)),
    CONSTRAINT `CK_food_businesses_status` CHECK (CAST(`Status` AS BINARY) IN ('PendingApproval', 'Approved', 'Suspended', 'Rejected')),
    CONSTRAINT `CK_food_businesses_version` CHECK (`Version` >= 1),
    CONSTRAINT `FK_food_businesses_food_businesses_PreviousOrganizationId` FOREIGN KEY (`PreviousOrganizationId`) REFERENCES `food_businesses` (`OrganizationId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_businesses_partner_organizations_OrganizationId` FOREIGN KEY (`OrganizationId`) REFERENCES `partner_organizations` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_businesses_users_ArchivedByUserId` FOREIGN KEY (`ArchivedByUserId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_businesses_users_RejectedByUserId` FOREIGN KEY (`RejectedByUserId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `partner_memberships` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OrganizationId` char(36) COLLATE ascii_general_ci NOT NULL,
    `UserId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Role` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Status` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `RevokedAtUtc` datetime(6) NULL,
    `Version` bigint NOT NULL DEFAULT 1,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_partner_memberships` PRIMARY KEY (`Id`),
    CONSTRAINT `AK_partner_memberships_Id_OrganizationId` UNIQUE (`Id`, `OrganizationId`),
    CONSTRAINT `CK_partner_memberships_revoked` CHECK ((CAST(`Status` AS BINARY) = 'Revoked') = (`RevokedAtUtc` IS NOT NULL)),
    CONSTRAINT `CK_partner_memberships_role` CHECK (CAST(`Role` AS BINARY) IN ('Owner', 'Manager', 'KitchenStaff')),
    CONSTRAINT `CK_partner_memberships_status` CHECK (CAST(`Status` AS BINARY) IN ('Active', 'Revoked')),
    CONSTRAINT `CK_partner_memberships_version` CHECK (`Version` >= 1),
    CONSTRAINT `FK_partner_memberships_partner_organizations_OrganizationId` FOREIGN KEY (`OrganizationId`) REFERENCES `partner_organizations` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_partner_memberships_users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_outlets` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OrganizationId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Kind` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Status` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Name` varchar(200) CHARACTER SET utf8mb4 NOT NULL,
    `Description` varchar(500) CHARACTER SET utf8mb4 NULL,
    `OffersDineIn` tinyint(1) NOT NULL DEFAULT FALSE,
    `OffersTakeaway` tinyint(1) NOT NULL DEFAULT FALSE,
    `OffersDelivery` tinyint(1) NOT NULL DEFAULT FALSE,
    `ContactPhone` varchar(32) CHARACTER SET utf8mb4 NOT NULL,
    `AddressLine1` varchar(300) CHARACTER SET utf8mb4 NOT NULL,
    `AddressLine2` varchar(300) CHARACTER SET utf8mb4 NULL,
    `City` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `State` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `PostalCode` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Country` varchar(2) CHARACTER SET utf8mb4 NOT NULL,
    `Latitude` decimal(9,6) NULL,
    `Longitude` decimal(9,6) NULL,
    `TimeZoneId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `FssaiNumber` varchar(14) CHARACTER SET utf8mb4 NULL,
    `FssaiExpiresOn` date NULL,
    `FssaiVerifiedAtUtc` datetime(6) NULL,
    `FssaiVerifiedByUserId` char(36) COLLATE ascii_general_ci NULL,
    `SubmittedFssaiNumber` varchar(14) CHARACTER SET utf8mb4 NULL,
    `SubmittedFssaiExpiresOn` date NULL,
    `FssaiSubmittedAtUtc` datetime(6) NULL,
    `FssaiSubmittedByUserId` char(36) COLLATE ascii_general_ci NULL,
    `FssaiRefusedAtUtc` datetime(6) NULL,
    `FssaiRefusalReasonCode` varchar(50) CHARACTER SET utf8mb4 NULL,
    `PausedAtUtc` datetime(6) NULL,
    `PausedUntilUtc` datetime(6) NULL,
    `PauseVersion` bigint NOT NULL DEFAULT 1,
    `ArchivedAtUtc` datetime(6) NULL,
    `ArchivedByUserId` char(36) COLLATE ascii_general_ci NULL,
    `ArchiveReasonCode` varchar(50) CHARACTER SET utf8mb4 NULL,
    `ArchiveNote` varchar(500) CHARACTER SET utf8mb4 NULL,
    `Version` bigint NOT NULL DEFAULT 1,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_food_outlets` PRIMARY KEY (`Id`),
    CONSTRAINT `AK_food_outlets_Id_OrganizationId` UNIQUE (`Id`, `OrganizationId`),
    CONSTRAINT `CK_food_outlets_archive` CHECK ((`ArchivedAtUtc` IS NULL) = (`ArchivedByUserId` IS NULL) AND (`ArchivedAtUtc` IS NULL) = (`ArchiveReasonCode` IS NULL)),
    CONSTRAINT `CK_food_outlets_archive_note` CHECK ((`ArchiveNote` IS NULL OR (`ArchiveReasonCode` IS NOT NULL AND TRIM(`ArchiveNote`) <> '')) AND (`ArchiveReasonCode` IS NULL OR `ArchiveReasonCode` <> 'other' OR `ArchiveNote` IS NOT NULL)),
    CONSTRAINT `CK_food_outlets_archive_status` CHECK (`ArchivedAtUtc` IS NULL OR CAST(`Status` AS BINARY) <> 'Active'),
    CONSTRAINT `CK_food_outlets_dine_in` CHECK (CAST(`Kind` AS BINARY) <> 'CloudKitchen' OR `OffersDineIn` = 0),
    CONSTRAINT `CK_food_outlets_kind` CHECK (CAST(`Kind` AS BINARY) IN ('Restaurant', 'CloudKitchen')),
    CONSTRAINT `CK_food_outlets_licence` CHECK ((`FssaiNumber` IS NULL) = (`FssaiExpiresOn` IS NULL) AND (`FssaiNumber` IS NULL) = (`FssaiVerifiedAtUtc` IS NULL) AND (`FssaiNumber` IS NULL) = (`FssaiVerifiedByUserId` IS NULL)),
    CONSTRAINT `CK_food_outlets_licence_numbers` CHECK ((`FssaiNumber` IS NULL OR REGEXP_LIKE(`FssaiNumber`, '^[0-9]{14}$')) AND (`SubmittedFssaiNumber` IS NULL OR REGEXP_LIKE(`SubmittedFssaiNumber`, '^[0-9]{14}$'))),
    CONSTRAINT `CK_food_outlets_licence_refused` CHECK ((`FssaiRefusedAtUtc` IS NULL) = (`FssaiRefusalReasonCode` IS NULL) AND (`FssaiRefusedAtUtc` IS NULL OR `SubmittedFssaiNumber` IS NULL)),
    CONSTRAINT `CK_food_outlets_licence_status` CHECK (CAST(`Status` AS BINARY) = 'Draft' OR `FssaiNumber` IS NOT NULL),
    CONSTRAINT `CK_food_outlets_licence_submitted` CHECK ((`SubmittedFssaiNumber` IS NULL) = (`SubmittedFssaiExpiresOn` IS NULL) AND (`SubmittedFssaiNumber` IS NULL) = (`FssaiSubmittedAtUtc` IS NULL) AND (`SubmittedFssaiNumber` IS NULL) = (`FssaiSubmittedByUserId` IS NULL)),
    CONSTRAINT `CK_food_outlets_pause` CHECK (`PausedUntilUtc` IS NULL OR (`PausedAtUtc` IS NOT NULL AND `PausedUntilUtc` > `PausedAtUtc`)),
    CONSTRAINT `CK_food_outlets_services` CHECK (CAST(`Status` AS BINARY) <> 'Active' OR `OffersDineIn` = 1 OR `OffersTakeaway` = 1 OR `OffersDelivery` = 1),
    CONSTRAINT `CK_food_outlets_status` CHECK (CAST(`Status` AS BINARY) IN ('Draft', 'Active', 'Deactivated')),
    CONSTRAINT `CK_food_outlets_versions` CHECK (`Version` >= 1 AND `PauseVersion` >= 1),
    CONSTRAINT `FK_food_outlets_food_businesses_OrganizationId` FOREIGN KEY (`OrganizationId`) REFERENCES `food_businesses` (`OrganizationId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_outlets_users_ArchivedByUserId` FOREIGN KEY (`ArchivedByUserId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_outlets_users_FssaiSubmittedByUserId` FOREIGN KEY (`FssaiSubmittedByUserId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_outlets_users_FssaiVerifiedByUserId` FOREIGN KEY (`FssaiVerifiedByUserId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_outlet_closures` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OutletId` char(36) COLLATE ascii_general_ci NOT NULL,
    `StartsAtUtc` datetime(6) NOT NULL,
    `EndsAtUtc` datetime(6) NOT NULL,
    `Reason` varchar(200) CHARACTER SET utf8mb4 NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `CancelledAtUtc` datetime(6) NULL,
    CONSTRAINT `PK_food_outlet_closures` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_food_outlet_closures_period` CHECK (`EndsAtUtc` > `StartsAtUtc`),
    CONSTRAINT `FK_food_outlet_closures_food_outlets_OutletId` FOREIGN KEY (`OutletId`) REFERENCES `food_outlets` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_outlet_hours` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OutletId` char(36) COLLATE ascii_general_ci NOT NULL,
    `DayOfWeek` tinyint NOT NULL,
    `OpensAt` time(6) NOT NULL,
    `ClosesAt` time(6) NOT NULL,
    CONSTRAINT `PK_food_outlet_hours` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_food_outlet_hours_day` CHECK (`DayOfWeek` BETWEEN 0 AND 6),
    CONSTRAINT `CK_food_outlet_hours_times` CHECK (`OpensAt` >= '00:00:00' AND `OpensAt` < '24:00:00' AND `ClosesAt` >= '00:00:00' AND `ClosesAt` < '24:00:00' AND (`OpensAt` <> `ClosesAt` OR `OpensAt` = '00:00:00')),
    CONSTRAINT `FK_food_outlet_hours_food_outlets_OutletId` FOREIGN KEY (`OutletId`) REFERENCES `food_outlets` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_outlet_staff` (
    `MembershipId` char(36) COLLATE ascii_general_ci NOT NULL,
    `OutletId` char(36) COLLATE ascii_general_ci NOT NULL,
    `OrganizationId` char(36) COLLATE ascii_general_ci NOT NULL,
    `AssignedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_food_outlet_staff` PRIMARY KEY (`MembershipId`, `OutletId`),
    CONSTRAINT `FK_food_outlet_staff_food_outlets_Outlet` FOREIGN KEY (`OutletId`, `OrganizationId`) REFERENCES `food_outlets` (`Id`, `OrganizationId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_food_outlet_staff_partner_memberships_Membership` FOREIGN KEY (`MembershipId`, `OrganizationId`) REFERENCES `partner_memberships` (`Id`, `OrganizationId`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_food_businesses_ArchivedByUserId` ON `food_businesses` (`ArchivedByUserId`);

CREATE INDEX `IX_food_businesses_PreviousOrganizationId` ON `food_businesses` (`PreviousOrganizationId`);

CREATE INDEX `IX_food_businesses_RejectedByUserId` ON `food_businesses` (`RejectedByUserId`);

CREATE INDEX `IX_food_businesses_Status_CreatedAtUtc` ON `food_businesses` (`Status`, `CreatedAtUtc`);

CREATE INDEX `IX_food_outlet_closures_OutletId_EndsAtUtc` ON `food_outlet_closures` (`OutletId`, `EndsAtUtc`);

CREATE UNIQUE INDEX `IX_food_outlet_hours_OutletId_DayOfWeek_OpensAt` ON `food_outlet_hours` (`OutletId`, `DayOfWeek`, `OpensAt`);

CREATE INDEX `IX_food_outlet_staff_Membership` ON `food_outlet_staff` (`MembershipId`, `OrganizationId`);

CREATE INDEX `IX_food_outlet_staff_Outlet` ON `food_outlet_staff` (`OutletId`, `OrganizationId`);

CREATE INDEX `IX_food_outlets_ArchivedByUserId` ON `food_outlets` (`ArchivedByUserId`);

CREATE INDEX `IX_food_outlets_FssaiSubmittedAtUtc` ON `food_outlets` (`FssaiSubmittedAtUtc`);

CREATE INDEX `IX_food_outlets_FssaiSubmittedByUserId` ON `food_outlets` (`FssaiSubmittedByUserId`);

CREATE INDEX `IX_food_outlets_FssaiVerifiedByUserId` ON `food_outlets` (`FssaiVerifiedByUserId`);

CREATE INDEX `IX_food_outlets_OrganizationId_Status_Name` ON `food_outlets` (`OrganizationId`, `Status`, `Name`);

CREATE INDEX `IX_food_outlets_Status_FssaiExpiresOn` ON `food_outlets` (`Status`, `FssaiExpiresOn`);

CREATE INDEX `IX_food_outlets_Status_PostalCode` ON `food_outlets` (`Status`, `PostalCode`);

CREATE INDEX `IX_partner_memberships_OrganizationId_Role_Status` ON `partner_memberships` (`OrganizationId`, `Role`, `Status`);

CREATE UNIQUE INDEX `IX_partner_memberships_OrganizationId_UserId` ON `partner_memberships` (`OrganizationId`, `UserId`);

CREATE INDEX `IX_partner_memberships_UserId_Status` ON `partner_memberships` (`UserId`, `Status`);

CREATE INDEX `IX_partner_organizations_DisplayName` ON `partner_organizations` (`DisplayName`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261226185543_AddFoodPartnerFoundation', '8.0.20');

COMMIT;

