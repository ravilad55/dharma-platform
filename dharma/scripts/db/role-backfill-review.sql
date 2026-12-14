-- =====================================================================================
-- Dharma: role backfill (REVIEW ONLY: NOT executed by any tool, migration or startup)
-- =====================================================================================
-- Why: since the authorization phase, access is decided by the user_roles table.
--   * Customer API: CustomerOnly requires the CUSTOMER role in the access token.
--   * Admin API: ADMIN / POOJA_SHOP are re-read from user_roles on every request.
-- Accounts created before roles were assigned at sign-in may have no user_roles row, so a
-- legitimate customer could be refused (403) on cart, address, order and pandit endpoints.
--
-- How to use:
--   1. Run SECTION A (read-only) and review the output with the product owner.
--   2. Take a database backup / snapshot.
--   3. Run SECTION B. It ends in ROLLBACK by default; check the reported counts,
--      then change ROLLBACK to COMMIT and run it again deliberately.
--   4. SECTION C lists accounts that are NOT changed and need a manual decision.
--
-- Scope and safety:
--   * Only users who have a customer_profiles row (that is, who signed in through the customer flow)
--     and have NO role at all receive CUSTOMER.
--   * ADMIN and POOJA_SHOP are never granted here. Admins come only from the bootstrap
--     command (Dharma.Admin.Api bootstrap-admin); shop owners need an explicit decision.
--   * No table, column, index or migration is created or altered.
--   * Re-running is harmless: INSERT IGNORE plus the NOT EXISTS filter.
--   * Affected users must sign in again (or refresh) to receive a token with the new role.
-- =====================================================================================

-- -------------------------------------------------------------------------------------
-- SECTION A: dry run (read-only)
-- -------------------------------------------------------------------------------------

-- A1. Role rows present
SELECT Id, Code, Description FROM roles ORDER BY Code;

-- A2. Users with no role, split by whether they have a customer profile
SELECT
    CASE WHEN cp.UserId IS NULL THEN 'no_customer_profile' ELSE 'has_customer_profile' END AS bucket,
    u.IsActive,
    COUNT(*) AS users
FROM users u
LEFT JOIN customer_profiles cp ON cp.UserId = u.Id
WHERE NOT EXISTS (SELECT 1 FROM user_roles ur WHERE ur.UserId = u.Id)
GROUP BY bucket, u.IsActive
ORDER BY bucket, u.IsActive;

-- A3. Exact rows SECTION B would insert (CUSTOMER for role-less users with a customer profile)
SELECT u.Id AS UserId, u.IsActive, u.CreatedAt
FROM users u
JOIN customer_profiles cp ON cp.UserId = u.Id
WHERE NOT EXISTS (SELECT 1 FROM user_roles ur WHERE ur.UserId = u.Id)
ORDER BY u.CreatedAt;

-- -------------------------------------------------------------------------------------
-- SECTION B: backfill (ends in ROLLBACK; change to COMMIT only after review)
-- -------------------------------------------------------------------------------------
START TRANSACTION;

-- B1. Make sure the CUSTOMER role row exists (same id the application uses: Role.Customer).
INSERT IGNORE INTO roles (Id, Code, Description)
VALUES ('11111111-1111-1111-1111-111111111111', 'CUSTOMER', 'Customer');

-- B2. Grant CUSTOMER to role-less users who have a customer profile.
--     The role id is looked up by code in case an older row used a different id.
INSERT IGNORE INTO user_roles (UserId, RoleId, AssignedAt)
SELECT u.Id, r.Id, UTC_TIMESTAMP(6)
FROM users u
JOIN customer_profiles cp ON cp.UserId = u.Id
JOIN roles r ON r.Code = 'CUSTOMER'
WHERE NOT EXISTS (SELECT 1 FROM user_roles ur WHERE ur.UserId = u.Id);

SELECT ROW_COUNT() AS customer_roles_granted;

-- B3. Verify: this should now return 0
SELECT COUNT(*) AS remaining_roleless_customers
FROM users u
JOIN customer_profiles cp ON cp.UserId = u.Id
WHERE NOT EXISTS (SELECT 1 FROM user_roles ur WHERE ur.UserId = u.Id);

ROLLBACK;   -- <-- change to COMMIT after reviewing the counts above

-- -------------------------------------------------------------------------------------
-- SECTION C: manual review (read-only); these accounts are deliberately NOT changed
-- -------------------------------------------------------------------------------------
-- Role-less users with no customer profile: for example the development shop owner seeded for
-- pooja_shops.OwnerUserId. Decide per account: POOJA_SHOP (shop owner), CUSTOMER, or leave as is.
SELECT u.Id AS UserId, u.IsActive, u.CreatedAt,
       (SELECT COUNT(*) FROM pooja_shops s WHERE s.OwnerUserId = u.Id) AS owned_shops
FROM users u
LEFT JOIN customer_profiles cp ON cp.UserId = u.Id
WHERE cp.UserId IS NULL
  AND NOT EXISTS (SELECT 1 FROM user_roles ur WHERE ur.UserId = u.Id)
ORDER BY owned_shops DESC, u.CreatedAt;

-- -------------------------------------------------------------------------------------
-- SECTION D: manual role assignment template (NOT run; per-account decision required)
-- -------------------------------------------------------------------------------------
-- For an account listed in SECTION C that the product owner approves as a shop owner.
-- Replace <USER_ID>, review, run with ROLLBACK first, then COMMIT only with approval.
-- Admins are never created here: use the bootstrap-admin command.
/*
START TRANSACTION;
INSERT IGNORE INTO roles (Id, Code, Description)
VALUES ('22222222-2222-2222-2222-222222222222', 'POOJA_SHOP', 'Pooja shop owner');
INSERT IGNORE INTO user_roles (UserId, RoleId, AssignedAt)
SELECT u.Id, r.Id, UTC_TIMESTAMP(6)
FROM users u JOIN roles r ON r.Code = 'POOJA_SHOP'
WHERE u.Id = '<USER_ID>'
  AND EXISTS (SELECT 1 FROM pooja_shops s WHERE s.OwnerUserId = u.Id);
SELECT ROW_COUNT() AS pooja_shop_roles_granted;
ROLLBACK;   -- <-- COMMIT only with approval
*/
