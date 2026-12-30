-- dharma-migrate script
-- from: 20261228142113_AddFoodOrders
-- to:   20261228170816_AddFoodPayments

START TRANSACTION;

ALTER TABLE `food_orders` DROP CONSTRAINT `CK_food_orders_codes`;

ALTER TABLE `food_orders` DROP CONSTRAINT `CK_food_orders_payment`;

ALTER TABLE `food_order_events` DROP CONSTRAINT `CK_food_order_events_codes`;

ALTER TABLE `food_outlets` ADD `CashEnabled` tinyint(1) NOT NULL DEFAULT FALSE;

ALTER TABLE `food_outlets` ADD `CashMaximumMinor` bigint NULL;

ALTER TABLE `food_orders` ADD `NextPaymentCheckAtUtc` datetime(6) NULL;

ALTER TABLE `food_orders` ADD `PaymentDueAtUtc` datetime(6) NULL;

ALTER TABLE `food_orders` ADD `PaymentNeedsReview` tinyint(1) NOT NULL DEFAULT FALSE;

UPDATE `food_orders` SET `PaymentDueAtUtc` = DATE_ADD(`CreatedAtUtc`, INTERVAL 10 MINUTE), `NextPaymentCheckAtUtc` = DATE_ADD(`CreatedAtUtc`, INTERVAL 10 MINUTE) WHERE `PaymentMethod` = 'Online';

CREATE TABLE `food_payment_attempts` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `OrderId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Number` int NOT NULL,
    `Provider` varchar(30) CHARACTER SET utf8mb4 NOT NULL,
    `Status` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `AmountMinor` bigint NOT NULL,
    `Currency` char(3) CHARACTER SET utf8mb4 NOT NULL,
    `GatewayOrderId` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NULL,
    `GatewayPaymentId` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NULL,
    `FailureCode` varchar(60) CHARACTER SET utf8mb4 NULL,
    `PaidAmountMinor` bigint NULL,
    `PaidCurrency` char(3) CHARACTER SET utf8mb4 NULL,
    `PaidAtUtc` datetime(6) NULL,
    `ReviewReason` varchar(40) CHARACTER SET utf8mb4 NULL,
    `ReviewSinceUtc` datetime(6) NULL,
    `CheckedAtUtc` datetime(6) NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    `UpdatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_food_payment_attempts` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_food_payment_attempts_codes` CHECK (CAST(`Status` AS BINARY) IN ('Pending', 'Initiated', 'Succeeded', 'Failed', 'Cancelled', 'RefundPending', 'Refunded') AND `Provider` <> ''),
    CONSTRAINT `CK_food_payment_attempts_open` CHECK (CAST(`Status` AS BINARY) <> 'Initiated' OR `GatewayOrderId` IS NOT NULL),
    CONSTRAINT `CK_food_payment_attempts_paid` CHECK ((CAST(`Status` AS BINARY) IN ('Succeeded', 'RefundPending', 'Refunded')) = (`PaidAtUtc` IS NOT NULL) AND (`PaidAtUtc` IS NULL) = (`PaidAmountMinor` IS NULL) AND (`PaidAtUtc` IS NULL) = (`PaidCurrency` IS NULL) AND (`PaidAtUtc` IS NULL) = (`GatewayPaymentId` IS NULL) AND (`PaidAtUtc` IS NULL OR (`GatewayOrderId` IS NOT NULL AND `PaidAmountMinor` >= 1))),
    CONSTRAINT `CK_food_payment_attempts_request` CHECK (`Number` BETWEEN 1 AND 5 AND `AmountMinor` >= 1 AND CAST(`Currency` AS BINARY) = 'INR'),
    CONSTRAINT `CK_food_payment_attempts_review` CHECK ((`ReviewReason` IS NULL) = (`ReviewSinceUtc` IS NULL) AND (`ReviewReason` IS NULL OR `PaidAtUtc` IS NOT NULL) AND (`ReviewReason` IS NULL OR CAST(`ReviewReason` AS BINARY) IN ('paid_late', 'paid_twice', 'wrong_amount', 'outlet_unavailable', 'account_inactive'))),
    CONSTRAINT `FK_food_payment_attempts_food_orders_OrderId` FOREIGN KEY (`OrderId`) REFERENCES `food_orders` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_payment_events` (
    `AttemptId` char(36) COLLATE ascii_general_ci NOT NULL,
    `Sequence` int NOT NULL,
    `FromStatus` varchar(20) CHARACTER SET utf8mb4 NULL,
    `ToStatus` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Source` varchar(20) CHARACTER SET utf8mb4 NOT NULL,
    `Reason` varchar(60) CHARACTER SET utf8mb4 NULL,
    `CorrelationId` varchar(128) CHARACTER SET utf8mb4 NOT NULL,
    `CreatedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_food_payment_events` PRIMARY KEY (`AttemptId`, `Sequence`),
    CONSTRAINT `CK_food_payment_events_codes` CHECK ((`FromStatus` IS NULL OR CAST(`FromStatus` AS BINARY) IN ('Pending', 'Initiated', 'Succeeded', 'Failed', 'Cancelled', 'RefundPending', 'Refunded')) AND CAST(`ToStatus` AS BINARY) IN ('Pending', 'Initiated', 'Succeeded', 'Failed', 'Cancelled', 'RefundPending', 'Refunded') AND CAST(`Source` AS BINARY) IN ('Customer', 'Provider', 'System')),
    CONSTRAINT `CK_food_payment_events_sequence` CHECK (`Sequence` >= 1 AND (`Sequence` = 1) = (`FromStatus` IS NULL)),
    CONSTRAINT `FK_food_payment_events_food_payment_attempts_AttemptId` FOREIGN KEY (`AttemptId`) REFERENCES `food_payment_attempts` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

CREATE TABLE `food_payment_notifications` (
    `Id` char(36) COLLATE ascii_general_ci NOT NULL,
    `Provider` varchar(30) CHARACTER SET utf8mb4 NOT NULL,
    `EventId` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
    `Kind` varchar(60) CHARACTER SET utf8mb4 NOT NULL,
    `AttemptId` char(36) COLLATE ascii_general_ci NULL,
    `PayloadHash` char(64) CHARACTER SET utf8mb4 NOT NULL,
    `OccurredAtUtc` datetime(6) NULL,
    `ReceivedAtUtc` datetime(6) NOT NULL,
    CONSTRAINT `PK_food_payment_notifications` PRIMARY KEY (`Id`),
    CONSTRAINT `CK_food_payment_notifications_values` CHECK (`Provider` <> '' AND `EventId` <> '' AND REGEXP_LIKE(`PayloadHash`, '^[0-9A-F]{64}$', 'c')),
    CONSTRAINT `FK_food_payment_notifications_food_payment_attempts_AttemptId` FOREIGN KEY (`AttemptId`) REFERENCES `food_payment_attempts` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;

ALTER TABLE `food_outlets` ADD CONSTRAINT `CK_food_outlets_cash` CHECK (`CashMaximumMinor` IS NULL OR `CashMaximumMinor` BETWEEN 1 AND 5000000);

CREATE INDEX `IX_food_orders_NextPaymentCheckAtUtc` ON `food_orders` (`NextPaymentCheckAtUtc`);

ALTER TABLE `food_orders` ADD CONSTRAINT `CK_food_orders_codes` CHECK (CAST(`OutletKind` AS BINARY) IN ('Restaurant', 'CloudKitchen') AND CAST(`Fulfilment` AS BINARY) IN ('Takeaway', 'Delivery') AND CAST(`Status` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled') AND CAST(`PaymentMethod` AS BINARY) IN ('Cod', 'Online'));

ALTER TABLE `food_orders` ADD CONSTRAINT `CK_food_orders_payment` CHECK ((CAST(`PaymentMethod` AS BINARY) = 'Cod' AND CAST(`Status` AS BINARY) = 'Placed' AND CAST(`PaymentStatus` AS BINARY) = 'Pending') OR (CAST(`PaymentMethod` AS BINARY) = 'Online' AND ((CAST(`Status` AS BINARY) = 'PendingPayment' AND CAST(`PaymentStatus` AS BINARY) IN ('Pending', 'Initiated', 'Failed')) OR (CAST(`Status` AS BINARY) IN ('Placed', 'Cancelled') AND CAST(`PaymentStatus` AS BINARY) IN ('Succeeded', 'RefundPending', 'Refunded')) OR (CAST(`Status` AS BINARY) = 'Expired' AND CAST(`PaymentStatus` AS BINARY) IN ('Cancelled', 'Succeeded', 'RefundPending', 'Refunded')))));

ALTER TABLE `food_orders` ADD CONSTRAINT `CK_food_orders_payment_time` CHECK ((CAST(`PaymentMethod` AS BINARY) = 'Online') = (`PaymentDueAtUtc` IS NOT NULL) AND (CAST(`PaymentMethod` AS BINARY) = 'Online' OR (`NextPaymentCheckAtUtc` IS NULL AND NOT `PaymentNeedsReview`)) AND (CAST(`Status` AS BINARY) <> 'PendingPayment' OR `NextPaymentCheckAtUtc` IS NOT NULL));

ALTER TABLE `food_order_events` ADD CONSTRAINT `CK_food_order_events_codes` CHECK ((`FromStatus` IS NULL OR CAST(`FromStatus` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled')) AND CAST(`ToStatus` AS BINARY) IN ('PendingPayment', 'Placed', 'Expired', 'Cancelled') AND CAST(`ActorType` AS BINARY) IN ('Customer', 'System') AND (CAST(`ActorType` AS BINARY) = 'Customer') = (`ActorUserId` IS NOT NULL));

CREATE UNIQUE INDEX `IX_food_payment_attempts_OrderId_Number` ON `food_payment_attempts` (`OrderId`, `Number`);

CREATE UNIQUE INDEX `IX_food_payment_attempts_Provider_GatewayOrderId` ON `food_payment_attempts` (`Provider`, `GatewayOrderId`);

CREATE UNIQUE INDEX `IX_food_payment_attempts_Provider_GatewayPaymentId` ON `food_payment_attempts` (`Provider`, `GatewayPaymentId`);

CREATE INDEX `IX_food_payment_attempts_ReviewSinceUtc` ON `food_payment_attempts` (`ReviewSinceUtc`);

CREATE INDEX `IX_food_payment_notifications_AttemptId` ON `food_payment_notifications` (`AttemptId`);

CREATE UNIQUE INDEX `IX_food_payment_notifications_Provider_EventId` ON `food_payment_notifications` (`Provider`, `EventId`);

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261228170816_AddFoodPayments', '8.0.20');

COMMIT;

