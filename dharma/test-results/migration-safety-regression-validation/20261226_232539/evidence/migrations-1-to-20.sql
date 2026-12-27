-- dharma-migrate script
-- from: empty
-- to:   20261222053057_AddAdminPasswordCredentials

CREATE TABLE IF NOT EXISTS `__EFMigrationsHistory` (
    `MigrationId` varchar(150) CHARACTER SET utf8mb4 NOT NULL,
    `ProductVersion` varchar(32) CHARACTER SET utf8mb4 NOT NULL,
    CONSTRAINT `PK___EFMigrationsHistory` PRIMARY KEY (`MigrationId`)
) CHARACTER SET=utf8mb4;

START TRANSACTION;

ALTER DATABASE CHARACTER SET utf8mb4;

CREATE TABLE `inbox_messages` (
    `EventId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Consumer` varchar(250) CHARACTER SET utf8mb4 NOT NULL,
    `ProcessedAt` datetime(6) NOT NULL,
    CONSTRAINT `PK_inbox_messages` PRIMARY KEY (`EventId`, `Consumer`)
) CHARACTER SET=utf8mb4;

CREATE TABLE `outbox_messages` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `EventType` varchar(250) CHARACTER SET utf8mb4 NOT NULL,
    `Payload` longtext CHARACTER SET utf8mb4 NOT NULL,
    `OccurredAt` datetime(6) NOT NULL,
    `PublishedAt` datetime(6) NULL,
    `IdempotencyKey` varchar(250) CHARACTER SET utf8mb4 NULL,
    CONSTRAINT `PK_outbox_messages` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_outbox_messages_PublishedAt_OccurredAt` ON `outbox_messages` (`PublishedAt`, `OccurredAt`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20260910110046_InitialFoundation', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE TABLE `otp_challenges` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `PhoneNormalized` varchar(32) CHARACTER SET utf8mb4 NOT NULL,
    `CodeHash` varchar(512) CHARACTER SET utf8mb4 NOT NULL,
    `State` int NOT NULL,
    `AttemptCount` int NOT NULL,
    `ExpiresAt` datetime(6) NOT NULL,
    `ResendAvailableAt` datetime(6) NOT NULL,
    `ConsumedAt` datetime(6) NULL,
    `CreatedAt` datetime(6) NOT NULL,
    CONSTRAINT `PK_otp_challenges` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;

CREATE TABLE `users` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `PhoneNormalized` varchar(32) CHARACTER SET utf8mb4 NOT NULL,
    `PhoneLookupHash` varchar(128) CHARACTER SET utf8mb4 NOT NULL,
    `DisplayName` varchar(200) CHARACTER SET utf8mb4 NULL,
    `IsActive` tinyint(1) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    CONSTRAINT `PK_users` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;

CREATE TABLE `sessions` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `UserId` char(36) COLLATE ascii_general_ci NOT NULL,
    `FamilyId` char(36) COLLATE ascii_general_ci NOT NULL,
    `State` int NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `LastSeenAt` datetime(6) NOT NULL,
    `ExpiresAt` datetime(6) NOT NULL,
    CONSTRAINT `PK_sessions` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_sessions_users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `refresh_token_nodes` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `SessionId` char(36) COLLATE ascii_general_ci NOT NULL,
    `FamilyId` char(36) COLLATE ascii_general_ci NOT NULL,
    `TokenHash` varchar(128) CHARACTER SET utf8mb4 NOT NULL,
    `ExpiresAt` datetime(6) NOT NULL,
    `ConsumedAt` datetime(6) NULL,
    `RevokedAt` datetime(6) NULL,
    CONSTRAINT `PK_refresh_token_nodes` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_refresh_token_nodes_sessions_SessionId` FOREIGN KEY (`SessionId`) REFERENCES `sessions` (`Id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_otp_challenges_PhoneNormalized_CreatedAt` ON `otp_challenges` (`PhoneNormalized`, `CreatedAt`);

CREATE INDEX `IX_otp_challenges_State_ExpiresAt` ON `otp_challenges` (`State`, `ExpiresAt`);

CREATE INDEX `IX_refresh_token_nodes_FamilyId_ExpiresAt` ON `refresh_token_nodes` (`FamilyId`, `ExpiresAt`);

CREATE INDEX `IX_refresh_token_nodes_SessionId` ON `refresh_token_nodes` (`SessionId`);

CREATE UNIQUE INDEX `IX_refresh_token_nodes_TokenHash` ON `refresh_token_nodes` (`TokenHash`);

CREATE INDEX `IX_sessions_FamilyId_State` ON `sessions` (`FamilyId`, `State`);

CREATE INDEX `IX_sessions_UserId_State_LastSeenAt` ON `sessions` (`UserId`, `State`, `LastSeenAt`);

CREATE UNIQUE INDEX `IX_users_PhoneLookupHash` ON `users` (`PhoneLookupHash`);

CREATE UNIQUE INDEX `IX_users_PhoneNormalized` ON `users` (`PhoneNormalized`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20260910150149_IdentityFoundation', '8.0.20');

COMMIT;

START TRANSACTION;

ALTER TABLE `users` ADD `CreatedBy` varchar(100) CHARACTER SET utf8mb4 NULL;

ALTER TABLE `users` ADD `UpdatedBy` varchar(100) CHARACTER SET utf8mb4 NULL;

ALTER TABLE `users` ADD `UpdatedAt` datetime(6) NOT NULL DEFAULT '2026-09-10 20:00:00';

CREATE TABLE `customer_profiles` (
    `UserId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Preferences` varchar(4000) CHARACTER SET utf8mb4 NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NOT NULL,
    CONSTRAINT `PK_customer_profiles` PRIMARY KEY (`UserId`),
    CONSTRAINT `FK_customer_profiles_users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4;

CREATE TABLE `roles` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `Code` varchar(50) CHARACTER SET utf8mb4 NOT NULL,
    `Description` varchar(200) CHARACTER SET utf8mb4 NULL,
    CONSTRAINT `PK_roles` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;

CREATE TABLE `auth_audit_events` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `EventType` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `UserId` char(36) COLLATE ascii_general_ci NULL,
    `SessionId` char(36) COLLATE ascii_general_ci NULL,
    `ChallengeId` char(36) COLLATE ascii_general_ci NULL,
    `Outcome` varchar(50) CHARACTER SET utf8mb4 NOT NULL,
    `Reason` varchar(100) CHARACTER SET utf8mb4 NULL,
    `CorrelationId` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `OccurredAt` datetime(6) NOT NULL,
    `SafeMetadata` varchar(1000) CHARACTER SET utf8mb4 NULL,
    CONSTRAINT `PK_auth_audit_events` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;

CREATE TABLE `user_roles` (
    `UserId` char(36) COLLATE ascii_general_ci NOT NULL,
    `RoleId` char(36) COLLATE ascii_general_ci NOT NULL,
    `AssignedAt` datetime(6) NOT NULL,
    CONSTRAINT `PK_user_roles` PRIMARY KEY (`UserId`, `RoleId`),
    CONSTRAINT `FK_user_roles_roles_RoleId` FOREIGN KEY (`RoleId`) REFERENCES `roles` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_user_roles_users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_auth_audit_events_CorrelationId` ON `auth_audit_events` (`CorrelationId`);

CREATE INDEX `IX_auth_audit_events_EventType_OccurredAt` ON `auth_audit_events` (`EventType`, `OccurredAt`);

CREATE INDEX `IX_auth_audit_events_UserId_OccurredAt` ON `auth_audit_events` (`UserId`, `OccurredAt`);

CREATE UNIQUE INDEX `IX_roles_Code` ON `roles` (`Code`);

CREATE INDEX `IX_user_roles_RoleId` ON `user_roles` (`RoleId`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20260910200000_IdentityCustomerAndAudit', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE TABLE `pooja_shops` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OwnerUserId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Name` varchar(200) CHARACTER SET utf8mb4 NOT NULL,
    `IsActive` tinyint(1) NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_pooja_shops` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_pooja_shops_users_OwnerUserId` FOREIGN KEY (`OwnerUserId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `product_categories` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `Name` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `Description` varchar(500) CHARACTER SET utf8mb4 NULL,
    `SortOrder` int NOT NULL,
    `IsActive` tinyint(1) NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_product_categories` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;

CREATE TABLE `products` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `PoojaShopId` char(36) COLLATE ascii_general_ci NOT NULL,
    `CategoryId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Name` varchar(200) CHARACTER SET utf8mb4 NOT NULL,
    `Description` varchar(2000) CHARACTER SET utf8mb4 NULL,
    `Price` decimal(18,2) NOT NULL,
    `Currency` varchar(3) CHARACTER SET utf8mb4 NOT NULL,
    `Sku` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `ImageUrl` varchar(500) CHARACTER SET utf8mb4 NULL,
    `IsActive` tinyint(1) NOT NULL,
    `IsAvailable` tinyint(1) NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_products` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_products_pooja_shops_PoojaShopId` FOREIGN KEY (`PoojaShopId`) REFERENCES `pooja_shops` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_products_product_categories_CategoryId` FOREIGN KEY (`CategoryId`) REFERENCES `product_categories` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_pooja_shops_OwnerUserId` ON `pooja_shops` (`OwnerUserId`);

CREATE INDEX `IX_pooja_shops_Name` ON `pooja_shops` (`Name`);

CREATE INDEX `IX_product_categories_IsActive_SortOrder` ON `product_categories` (`IsActive`, `SortOrder`);

CREATE UNIQUE INDEX `IX_product_categories_Name` ON `product_categories` (`Name`);

CREATE INDEX `IX_products_CategoryId_IsActive_IsAvailable` ON `products` (`CategoryId`, `IsActive`, `IsAvailable`);

CREATE UNIQUE INDEX `IX_products_PoojaShopId_Sku` ON `products` (`PoojaShopId`, `Sku`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20260914060320_AddPoojaSamagriCatalog', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE TABLE `carts` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `CustomerId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ShopId` char(36) COLLATE ascii_general_ci NULL,
    `Currency` varchar(3) CHARACTER SET utf8mb4 NOT NULL,
    `Status` int NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_carts` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_carts_pooja_shops_ShopId` FOREIGN KEY (`ShopId`) REFERENCES `pooja_shops` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_carts_users_CustomerId` FOREIGN KEY (`CustomerId`) REFERENCES `users` (`Id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4;

CREATE TABLE `cart_items` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `CartId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ProductId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Quantity` int NOT NULL,
    `UnitPrice` decimal(18,2) NOT NULL,
    `Currency` varchar(3) CHARACTER SET utf8mb4 NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_cart_items` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_cart_items_carts_CartId` FOREIGN KEY (`CartId`) REFERENCES `carts` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_cart_items_products_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `products` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_cart_items_CartId` ON `cart_items` (`CartId`);

CREATE UNIQUE INDEX `IX_cart_items_CartId_ProductId` ON `cart_items` (`CartId`, `ProductId`);

CREATE INDEX `IX_cart_items_ProductId` ON `cart_items` (`ProductId`);

CREATE UNIQUE INDEX `IX_carts_CustomerId` ON `carts` (`CustomerId`);

CREATE INDEX `IX_carts_ShopId_Status` ON `carts` (`ShopId`, `Status`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20260914083949_AddShoppingCart', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE TABLE `orders` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OrderNumber` varchar(32) CHARACTER SET utf8mb4 NOT NULL,
    `CustomerId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ShopId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Status` int NOT NULL,
    `Currency` varchar(3) CHARACTER SET utf8mb4 NOT NULL,
    `Subtotal` decimal(18,2) NOT NULL,
    `TaxAmount` decimal(18,2) NOT NULL,
    `DiscountAmount` decimal(18,2) NOT NULL,
    `DeliveryFee` decimal(18,2) NOT NULL,
    `TotalAmount` decimal(18,2) NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_orders` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_orders_pooja_shops_ShopId` FOREIGN KEY (`ShopId`) REFERENCES `pooja_shops` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_orders_users_CustomerId` FOREIGN KEY (`CustomerId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `order_addresses` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OrderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ContactName` varchar(200) CHARACTER SET utf8mb4 NOT NULL,
    `ContactPhone` varchar(32) CHARACTER SET utf8mb4 NOT NULL,
    `AddressLine1` varchar(300) CHARACTER SET utf8mb4 NOT NULL,
    `AddressLine2` varchar(300) CHARACTER SET utf8mb4 NULL,
    `City` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `State` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `PostalCode` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Country` varchar(2) CHARACTER SET utf8mb4 NOT NULL,
    `Latitude` decimal(9,6) NULL,
    `Longitude` decimal(9,6) NULL,
    CONSTRAINT `PK_order_addresses` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_order_addresses_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `orders` (`Id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4;

CREATE TABLE `order_items` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OrderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ProductId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ProductNameSnapshot` varchar(200) CHARACTER SET utf8mb4 NOT NULL,
    `SkuSnapshot` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `Quantity` int NOT NULL,
    `UnitPrice` decimal(18,2) NOT NULL,
    `TaxAmount` decimal(18,2) NOT NULL,
    `DiscountAmount` decimal(18,2) NOT NULL,
    `LineTotal` decimal(18,2) NOT NULL,
    `Currency` varchar(3) CHARACTER SET utf8mb4 NOT NULL,
    CONSTRAINT `PK_order_items` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_order_items_quantity_positive` CHECK (Quantity > 0),
    CONSTRAINT `FK_order_items_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `orders` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_order_items_products_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `products` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `order_status_history` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OrderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `FromStatus` int NULL,
    `ToStatus` int NOT NULL,
    `Actor` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `Reason` varchar(1000) CHARACTER SET utf8mb4 NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_order_status_history` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_order_status_history_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `orders` (`Id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4;

CREATE UNIQUE INDEX `IX_order_addresses_OrderId` ON `order_addresses` (`OrderId`);

CREATE INDEX `IX_order_items_OrderId` ON `order_items` (`OrderId`);

CREATE INDEX `IX_order_items_ProductId` ON `order_items` (`ProductId`);

CREATE INDEX `IX_order_status_history_OrderId_CreatedAtUtc` ON `order_status_history` (`OrderId`, `CreatedAtUtc`);

CREATE INDEX `IX_orders_CustomerId_Status_CreatedAtUtc` ON `orders` (`CustomerId`, `Status`, `CreatedAtUtc`);

CREATE UNIQUE INDEX `IX_orders_OrderNumber` ON `orders` (`OrderNumber`);

CREATE INDEX `IX_orders_ShopId_Status_CreatedAtUtc` ON `orders` (`ShopId`, `Status`, `CreatedAtUtc`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20260914182002_AddOrderPersistence', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE TABLE `customer_addresses` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `CustomerId` char(36) COLLATE ascii_general_ci NOT NULL,
    `DefaultForCustomerId` char(36) COLLATE ascii_general_ci NULL,
    `Label` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `ContactName` varchar(200) CHARACTER SET utf8mb4 NOT NULL,
    `ContactPhone` varchar(32) CHARACTER SET utf8mb4 NOT NULL,
    `AddressLine1` varchar(300) CHARACTER SET utf8mb4 NOT NULL,
    `AddressLine2` varchar(300) CHARACTER SET utf8mb4 NULL,
    `City` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `State` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `PostalCode` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Country` varchar(2) CHARACTER SET utf8mb4 NOT NULL,
    `Latitude` decimal(9,6) NULL,
    `Longitude` decimal(9,6) NULL,
    `IsDefault` tinyint(1) NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_customer_addresses` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_customer_addresses_users_CustomerId` FOREIGN KEY (`CustomerId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_customer_addresses_CustomerId_IsDefault_CreatedAtUtc` ON `customer_addresses` (`CustomerId`, `IsDefault`, `CreatedAtUtc`);

CREATE UNIQUE INDEX `IX_customer_addresses_DefaultForCustomerId` ON `customer_addresses` (`DefaultForCustomerId`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20260914184510_AddCustomerAddresses', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE TABLE `order_idempotency_records` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `CustomerId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Key` varchar(250) CHARACTER SET utf8mb4 NOT NULL,
    `RequestFingerprint` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `OrderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_order_idempotency_records` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_order_idempotency_records_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `orders` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_order_idempotency_records_users_CustomerId` FOREIGN KEY (`CustomerId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE UNIQUE INDEX `IX_order_idempotency_records_CustomerId_Key` ON `order_idempotency_records` (`CustomerId`, `Key`);

CREATE INDEX `IX_order_idempotency_records_OrderId` ON `order_idempotency_records` (`OrderId`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20260914192252_AddOrderIdempotency', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE INDEX `IX_orders_CustomerId_CreatedAtUtc` ON `orders` (`CustomerId`, `CreatedAtUtc`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20260915085227_AddCustomerOrderHistoryIndex', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE TABLE `pandits` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `DisplayName` varchar(200) CHARACTER SET utf8mb4 NOT NULL,
    `ImageUrl` varchar(500) CHARACTER SET utf8mb4 NULL,
    `ShortDescription` varchar(2000) CHARACTER SET utf8mb4 NULL,
    `ExperienceYears` int NOT NULL,
    `City` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `State` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `Languages` varchar(500) CHARACTER SET utf8mb4 NOT NULL,
    `Rating` decimal(3,2) NOT NULL,
    `ReviewCount` int NOT NULL,
    `IsAvailable` tinyint(1) NOT NULL,
    `IsActive` tinyint(1) NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_pandits` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;

CREATE TABLE `pandit_services` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `PanditId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Name` varchar(200) CHARACTER SET utf8mb4 NOT NULL,
    `Description` varchar(2000) CHARACTER SET utf8mb4 NULL,
    `DurationMinutes` int NOT NULL,
    `Price` decimal(18,2) NOT NULL,
    `Currency` varchar(3) CHARACTER SET utf8mb4 NOT NULL,
    `IsActive` tinyint(1) NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_pandit_services` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_pandit_services_pandits_PanditId` FOREIGN KEY (`PanditId`) REFERENCES `pandits` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_pandit_services_PanditId_IsActive` ON `pandit_services` (`PanditId`, `IsActive`);

CREATE INDEX `IX_pandits_IsActive_City_IsAvailable` ON `pandits` (`IsActive`, `City`, `IsAvailable`);

CREATE INDEX `IX_pandits_IsActive_State` ON `pandits` (`IsActive`, `State`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20260924165458_AddPanditDiscovery', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE TABLE `booking_slots` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `PanditId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ServiceId` char(36) COLLATE ascii_general_ci NOT NULL,
    `StartAtUtc` datetime(6) NOT NULL,
    `EndAtUtc` datetime(6) NOT NULL,
    `Status` int NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_booking_slots` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_booking_slots_pandit_services_ServiceId` FOREIGN KEY (`ServiceId`) REFERENCES `pandit_services` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_booking_slots_pandits_PanditId` FOREIGN KEY (`PanditId`) REFERENCES `pandits` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_booking_slots_PanditId_ServiceId_StartAtUtc` ON `booking_slots` (`PanditId`, `ServiceId`, `StartAtUtc`);

CREATE INDEX `IX_booking_slots_ServiceId_Status` ON `booking_slots` (`ServiceId`, `Status`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261016133614_AddBookingSlots', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE TABLE `admin_audit_events` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OccurredAtUtc` datetime(6) NOT NULL,
    `ActorUserId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ActorSessionId` char(36) COLLATE ascii_general_ci NULL,
    `Action` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `TargetType` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `TargetId` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `Outcome` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Reason` varchar(100) CHARACTER SET utf8mb4 NULL,
    `CorrelationId` varchar(128) CHARACTER SET utf8mb4 NOT NULL,
    `Changes` json NULL,
    CONSTRAINT `PK_admin_audit_events` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;

CREATE INDEX `IX_admin_audit_events_ActorUserId_OccurredAtUtc` ON `admin_audit_events` (`ActorUserId`, `OccurredAtUtc`);

CREATE INDEX `IX_admin_audit_events_CorrelationId` ON `admin_audit_events` (`CorrelationId`);

CREATE INDEX `IX_admin_audit_events_OccurredAtUtc` ON `admin_audit_events` (`OccurredAtUtc`);

CREATE INDEX `IX_admin_audit_events_TargetType_TargetId_OccurredAtUtc` ON `admin_audit_events` (`TargetType`, `TargetId`, `OccurredAtUtc`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261214085603_AddAdminAuditEvents', '8.0.20');

COMMIT;

START TRANSACTION;

ALTER TABLE `products` ADD `ApprovalStatus` varchar(20) CHARACTER SET utf8mb4 NOT NULL DEFAULT 'Approved';

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261214094716_AddProductApprovalStatus', '8.0.20');

COMMIT;

START TRANSACTION;

ALTER TABLE `pooja_shops` ADD `OperatedBy` varchar(20) CHARACTER SET utf8mb4 NOT NULL DEFAULT 'Partner';

ALTER TABLE `pooja_shops` ADD `Description` varchar(500) CHARACTER SET utf8mb4 NULL;

ALTER TABLE `pooja_shops` ADD `ContactPhone` varchar(32) CHARACTER SET utf8mb4 NULL;

ALTER TABLE `pooja_shops` ADD `ContactEmail` varchar(254) CHARACTER SET utf8mb4 NULL;

ALTER TABLE `pooja_shops` ADD `City` varchar(100) CHARACTER SET utf8mb4 NULL;

ALTER TABLE `pooja_shops` MODIFY COLUMN `OwnerUserId` char(36) COLLATE ascii_general_ci NULL;

UPDATE `pooja_shops` SET `OperatedBy` = 'Dharma', `OwnerUserId` = NULL WHERE `Id` = '0f2eff0a-93e9-42a9-ae8b-2e702e4c57bb';

ALTER TABLE `pooja_shops` ADD CONSTRAINT `CK_pooja_shops_OperatedBy_Owner` CHECK ((CAST(`OperatedBy` AS BINARY) = 'Dharma' AND `OwnerUserId` IS NULL) OR (CAST(`OperatedBy` AS BINARY) = 'Partner' AND `OwnerUserId` IS NOT NULL));

CREATE INDEX `IX_pooja_shops_OperatedBy_IsActive_Name` ON `pooja_shops` (`OperatedBy`, `IsActive`, `Name`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261214144613_AddShopOperatingModel', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE TABLE `inventory_items` (
    `ProductId` char(36) COLLATE ascii_general_ci NOT NULL,
    `OnHandQuantity` int NOT NULL,
    `ReservedQuantity` int NOT NULL,
    `Unit` varchar(10) CHARACTER SET utf8mb4 NOT NULL,
    `LowStockThreshold` int NULL,
    `LastMovementNumber` int NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_inventory_items` PRIMARY KEY (`ProductId`),
    CONSTRAINT `CK_inventory_items_LowStockThreshold` CHECK (`LowStockThreshold` IS NULL OR `LowStockThreshold` >= 0),
    CONSTRAINT `CK_inventory_items_Quantities` CHECK (`OnHandQuantity` >= 0 AND `ReservedQuantity` >= 0 AND `ReservedQuantity` <= `OnHandQuantity`),
    CONSTRAINT `CK_inventory_items_Unit` CHECK (CAST(`Unit` AS BINARY) = 'Piece' OR CAST(`Unit` AS BINARY) = 'Pack'),
    CONSTRAINT `FK_inventory_items_products_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `products` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `inventory_movements` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `ProductId` char(36) COLLATE ascii_general_ci NOT NULL,
    `MovementNumber` int NOT NULL,
    `ShopId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Type` varchar(30) CHARACTER SET utf8mb4 NOT NULL,
    `ReasonCode` varchar(50) CHARACTER SET utf8mb4 NULL,
    `OnHandBefore` int NOT NULL,
    `OnHandDelta` int NOT NULL,
    `OnHandAfter` int NOT NULL,
    `ReservedDelta` int NOT NULL,
    `ReservedAfter` int NOT NULL,
    `ReferenceNumber` varchar(100) CHARACTER SET utf8mb4 NULL,
    `Note` varchar(500) CHARACTER SET utf8mb4 NULL,
    `ActorType` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `ActorUserId` char(36) COLLATE ascii_general_ci NULL,
    `RequestKey` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
    `RequestLine` int NOT NULL,
    `RequestFingerprint` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `CorrelationId` varchar(128) CHARACTER SET utf8mb4 NOT NULL,
    `OccurredAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_inventory_movements` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_inventory_movements_NotEmpty` CHECK (`OnHandDelta` <> 0 OR `ReservedDelta` <> 0 OR `MovementNumber` = 1),
    CONSTRAINT `CK_inventory_movements_OnHandArithmetic` CHECK (`OnHandBefore` + `OnHandDelta` = `OnHandAfter`),
    CONSTRAINT `CK_inventory_movements_Quantities` CHECK (`OnHandBefore` >= 0 AND `OnHandAfter` >= 0 AND `ReservedAfter` >= 0 AND `ReservedAfter` <= `OnHandAfter`),
    CONSTRAINT `FK_inventory_movements_inventory_items_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `inventory_items` (`ProductId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_inventory_movements_pooja_shops_ShopId` FOREIGN KEY (`ShopId`) REFERENCES `pooja_shops` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE UNIQUE INDEX `IX_inventory_movements_ProductId_MovementNumber` ON `inventory_movements` (`ProductId`, `MovementNumber`);

CREATE UNIQUE INDEX `IX_inventory_movements_ProductId_RequestKey_RequestLine` ON `inventory_movements` (`ProductId`, `RequestKey`, `RequestLine`);

CREATE INDEX `IX_inventory_movements_ShopId_OccurredAtUtc` ON `inventory_movements` (`ShopId`, `OccurredAtUtc`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261216070847_AddInventoryItemsAndMovements', '8.0.20');

COMMIT;

START TRANSACTION;

ALTER TABLE `inventory_movements` ADD CONSTRAINT `AK_inventory_movements_Id_ProductId_ShopId` UNIQUE (`Id`, `ProductId`, `ShopId`);

CREATE TABLE `inventory_stock_counts` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `ProductId` char(36) COLLATE ascii_general_ci NOT NULL,
    `ShopId` char(36) COLLATE ascii_general_ci NOT NULL,
    `MovementId` char(36) COLLATE ascii_general_ci NULL,
    `ExpectedQuantity` int NOT NULL,
    `CountedQuantity` int NOT NULL,
    `ReservedQuantity` int NOT NULL,
    `ResultVersionUtc` datetime(6) NOT NULL,
    `Note` varchar(500) CHARACTER SET utf8mb4 NULL,
    `ActorType` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `ActorUserId` char(36) COLLATE ascii_general_ci NOT NULL,
    `RequestKey` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
    `RequestFingerprint` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `CorrelationId` varchar(128) CHARACTER SET utf8mb4 NOT NULL,
    `OccurredAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_inventory_stock_counts` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_inventory_stock_counts_MovementOnlyForDifference` CHECK ((`MovementId` IS NULL) = (`CountedQuantity` = `ExpectedQuantity`)),
    CONSTRAINT `CK_inventory_stock_counts_Quantities` CHECK (`ExpectedQuantity` >= 0 AND `CountedQuantity` >= 0 AND `ReservedQuantity` >= 0 AND `ReservedQuantity` <= `ExpectedQuantity` AND `ReservedQuantity` <= `CountedQuantity`),
    CONSTRAINT `FK_inventory_stock_counts_inventory_items_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `inventory_items` (`ProductId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_inventory_stock_counts_inventory_movements_Movement` FOREIGN KEY (`MovementId`, `ProductId`, `ShopId`) REFERENCES `inventory_movements` (`Id`, `ProductId`, `ShopId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_inventory_stock_counts_pooja_shops_ShopId` FOREIGN KEY (`ShopId`) REFERENCES `pooja_shops` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE UNIQUE INDEX `IX_inventory_stock_counts_MovementId` ON `inventory_stock_counts` (`MovementId`);

CREATE UNIQUE INDEX `IX_inventory_stock_counts_MovementId_ProductId_ShopId` ON `inventory_stock_counts` (`MovementId`, `ProductId`, `ShopId`);

CREATE UNIQUE INDEX `IX_inventory_stock_counts_ProductId_RequestKey` ON `inventory_stock_counts` (`ProductId`, `RequestKey`);

CREATE INDEX `IX_inventory_stock_counts_ShopId_OccurredAtUtc` ON `inventory_stock_counts` (`ShopId`, `OccurredAtUtc`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261216144726_AddInventoryStockCounts', '8.0.20');

COMMIT;

START TRANSACTION;

ALTER TABLE `orders` ADD `Version` bigint NOT NULL DEFAULT 1;

CREATE TABLE `order_action_requests` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OrderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Operation` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `RequestKey` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
    `RequestFingerprint` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `ActorType` varchar(10) CHARACTER SET utf8mb4 NOT NULL,
    `ActorUserId` char(36) COLLATE ascii_general_ci NULL,
    `FromStatus` int NOT NULL,
    `ToStatus` int NOT NULL,
    `ResultVersion` bigint NOT NULL,
    `StatusHistoryId` char(36) COLLATE ascii_general_ci NULL,
    `ReasonCode` varchar(30) CHARACTER SET utf8mb4 NULL,
    `Note` varchar(500) CHARACTER SET utf8mb4 NULL,
    `CorrelationId` varchar(128) CHARACTER SET utf8mb4 NOT NULL,
    `OccurredAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_order_action_requests` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_order_action_requests_actor` CHECK (CAST(`ActorType` AS BINARY) IN ('Admin', 'Partner', 'Customer', 'System') AND (`ActorUserId` IS NULL) = (CAST(`ActorType` AS BINARY) = 'System')),
    CONSTRAINT `CK_order_action_requests_history` CHECK ((`StatusHistoryId` IS NULL) = (`FromStatus` = `ToStatus`)),
    CONSTRAINT `CK_order_action_requests_operation` CHECK (CAST(`Operation` AS BINARY) IN ('confirm', 'start_processing', 'ready', 'cancel')),
    CONSTRAINT `CK_order_action_requests_version` CHECK (`ResultVersion` >= 1),
    CONSTRAINT `FK_order_action_requests_order_status_history_StatusHistoryId` FOREIGN KEY (`StatusHistoryId`) REFERENCES `order_status_history` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_order_action_requests_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `orders` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

ALTER TABLE `orders` ADD CONSTRAINT `CK_orders_version_positive` CHECK (`Version` >= 1);

CREATE INDEX `IX_order_action_requests_OrderId_OccurredAtUtc` ON `order_action_requests` (`OrderId`, `OccurredAtUtc`);

CREATE UNIQUE INDEX `IX_order_action_requests_OrderId_RequestKey` ON `order_action_requests` (`OrderId`, `RequestKey`);

CREATE INDEX `IX_order_action_requests_StatusHistoryId` ON `order_action_requests` (`StatusHistoryId`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261218195916_AddOrderActions', '8.0.20');

COMMIT;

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

START TRANSACTION;

ALTER TABLE `order_action_requests` DROP CONSTRAINT `CK_order_action_requests_operation`;

ALTER TABLE `order_action_requests` ADD CONSTRAINT `CK_order_action_requests_operation` CHECK (CAST(`Operation` AS BINARY) IN ('confirm', 'start_processing', 'ready', 'dispatch', 'deliver', 'cancel', 'expire') AND (CAST(`Operation` AS BINARY) <> 'expire' OR CAST(`ActorType` AS BINARY) = 'System'));

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261221114921_AddDeliverOrderAction', '8.0.20');

COMMIT;

START TRANSACTION;

CREATE TABLE `admin_password_credentials` (
    `UserId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Username` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `NormalizedUsername` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `PasswordHash` varchar(256) CHARACTER SET utf8mb4 NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NOT NULL,
    `PasswordChangedAt` datetime(6) NOT NULL,
    CONSTRAINT `PK_admin_password_credentials` PRIMARY KEY (`UserId`),
    CONSTRAINT `FK_admin_password_credentials_users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE UNIQUE INDEX `IX_admin_password_credentials_NormalizedUsername` ON `admin_password_credentials` (`NormalizedUsername`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261222053057_AddAdminPasswordCredentials', '8.0.20');

COMMIT;

