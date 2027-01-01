-- =====================================================================================
-- Dharma: privileges of the runtime application database user
-- (Dharma.Api and Dharma.Admin.Api). Approved Phase 0 decision 1, 2026-12-14.
-- Inventory step 1, 2026-12-16: the stock ledger (inventory_movements) is protected too.
-- Grants review, 2026-12-16: the migration history is read-only, every other way to change a
-- protected table that the procedure can see is refused, and unreadable metadata is an error.
-- Final correction, 2026-12-16: database-level grants name exactly one database (wildcards are
-- escaped), and the authentication audit (auth_audit_events) is append-only too.
-- Inventory step 2, 2026-12-16: the stock counts (inventory_stock_counts) are append-only too.
-- Phase 6 stage B, 2026-12-19: reservations (inventory_reservations), recorded order actions
-- (order_action_requests) and the status history of orders (order_status_history) are append-only too.
-- Phase 6 stage C, 2026-12-20: the keys of checkout requests (order_idempotency_records) are append-only too.
-- Food phase 4C, 2026-12-28: the copies in food orders (food_order_items, food_order_item_addons,
-- food_order_contacts) and their events (food_order_events) are append-only too.
-- Food phase 4D, 2026-12-28: the events of food payments (food_payment_events) and the notifications of
-- payment providers (food_payment_notifications) are append-only too.
-- Pandit phase 1, 2026-12-30: the history of verifications (pandit_verifications) and their checks
-- (pandit_verification_checks) are append-only too.
-- Pandit phase 2, 2026-12-31: the keys of creation requests (pandit_creation_requests) are append-only too.
-- Pandit phase 3, 2026-12-31: the history of the Pooja catalogue (pooja_events) is append-only too.
-- Pandit phase 4A, 2026-12-31: the history of the schedules (pandit_schedule_events) is append-only too.
-- Pandit phase 5A, 2027-01-01: the copies in bookings (pooja_booking_charges, pooja_booking_samagri) and the history
-- of bookings (pooja_booking_events) are append-only too. The contact data (pooja_booking_contacts) are not: they can be deleted.
-- =====================================================================================
-- Result for the runtime user:
--
--   Table                                      SELECT  INSERT  UPDATE  DELETE
--   admin_audit_events, auth_audit_events,
--   inventory_movements,
--   inventory_stock_counts,
--   inventory_reservations,
--   order_action_requests,
--   order_status_history,
--   order_idempotency_records,
--   food_order_items, food_order_item_addons,
--   food_order_contacts, food_order_events,
--   food_payment_events,
--   food_payment_notifications,
--   pandit_verifications,
--   pandit_verification_checks,
--   pandit_creation_requests,
--   pooja_events,
--   pandit_schedule_events,
--   pooja_booking_charges,
--   pooja_booking_samagri,
--   pooja_booking_events                       yes     yes     no      no
--   __EFMigrationsHistory                      yes     no      no      no
--   every other base table                     yes     yes     yes     yes
--
-- TRUNCATE and DROP need the DROP privilege, which the runtime user never gets.
--
-- A foreign key with ON DELETE CASCADE gets around this table: MySQL checks no privileges on the rows a
-- cascade deletes. Every foreign key of an append-only table must therefore be ON DELETE RESTRICT.
--
-- Why a procedure: MySQL cannot subtract one table from a database-level grant. SELECT is granted
-- on the database; INSERT, UPDATE and DELETE are granted table by table.
--
-- How to use (DBA / deployment pipeline, with the migration or admin account, never with the
-- runtime user itself):
--   1. Run this file to create the procedure (mysql client: `mysql ... <database> < this-file`).
--      Run it again whenever this file has changed: an older procedure does not know the newer rules.
--   2. After EVERY migration run, before the new application version starts:
--        CALL dharma_grant_runtime_privileges('<database>', '<runtime user>', '<host>');
--      Until then the runtime user can read a new table but not insert, update or delete in it.
--   3. Call it again after any change to the privileges or roles of the runtime user, and after
--      changing partial_revokes on the server (see "Database name"). It checks the moment of the call;
--      it does not watch for later changes.
--   4. Call it once for every host of the runtime user. It handles only the one account
--      ('user'@'host') it is given.
--
-- Database name: pass the plain name, without backslashes. In a database-level grant MySQL reads "_" as
-- any one character and "%" as any characters, also inside backticks, so a grant on `my_db` would cover
-- `myXdb` too. The procedure writes `my\_db`. In table-level grants MySQL takes the name literally; there
-- the plain name is correct. With partial_revokes = ON MySQL takes every name literally, and the procedure
-- writes the plain name everywhere.
--
-- GRANTED: what the table above shows, and nothing else.
--
-- REMOVED (the last result set lists every REVOKE that was executed):
--   * INSERT, UPDATE, DELETE on the whole database. The table-level grants replace them.
--   * SELECT, INSERT, UPDATE, DELETE on the unescaped database name, if it contains "_" or "%" (older
--     versions of this file granted that). The user loses access to other databases it happened to match.
--   * UPDATE, DELETE on the append-only tables of the list above, for the table or for columns.
--   * INSERT, UPDATE, DELETE on __EFMigrationsHistory, for the table or for columns.
--
-- REFUSED with SQLSTATE 45000 before anything is changed. Somebody granted these on purpose or by
-- mistake; the procedure does not guess which, and does not revoke them:
--   * Global (*.*): everything except SELECT, SHOW VIEW, SHOW DATABASES, PROCESS, REFERENCES,
--     LOCK TABLES, CREATE TEMPORARY TABLES and REPLICATION CLIENT. Every dynamic privilege.
--   * On the database: everything except the three removed ones and SELECT, SHOW VIEW, REFERENCES,
--     LOCK TABLES, CREATE TEMPORARY TABLES. So ALL, DROP (it also allows TRUNCATE), ALTER, TRIGGER,
--     EXECUTE, GRANT OPTION and the like are refused. On the unescaped name of a database with "_" or
--     "%", everything except SELECT, INSERT, UPDATE and DELETE is refused.
--   * The same privileges, and INSERT, UPDATE, DELETE, through a database name with a wildcard that
--     matches the database, or through a grant to the same user name at another host or to the
--     anonymous user. MySQL can apply those to this user as well.
--   * On a protected table: everything except the removed ones, SELECT, SHOW VIEW and REFERENCES
--     (and INSERT, where the table above allows it).
--   * INSERT, UPDATE, DELETE on a view of the database: a view can write to a protected table.
--   * More than SELECT on the mysql system schema: it could be used to change the privileges.
--   * Any role (also a harmless one, and any mandatory_roles on the server), any PROXY grant, and any
--     grant on a routine: what they allow can change later or depends on somebody else's privileges.
--
-- RETAINED, not reported: the harmless privileges named above (also SELECT through a wildcard that
-- somebody granted, such as `dharma%`), other privileges on unprotected tables (for example ALTER on
-- products), and privileges on other databases.
--
-- The same checks run again after the changes. If anything is left, the procedure fails.
--
-- Privileges of the account that calls it (SQL SECURITY INVOKER: nobody gains rights by calling it):
--   * EXECUTE on the procedure; to install it also CREATE ROUTINE and ALTER ROUTINE on the database.
--   * SELECT, INSERT, UPDATE and DELETE on the database WITH GRANT OPTION (escape the name there too).
--   * SELECT on the mysql system schema. The procedure reads the privilege tables there directly, so a
--     missing privilege is an error and can never look like "no grants found".
--
-- Not covered:
--   * Other accounts (migration account, root) and privileges granted after the call.
--   * Views and routines in OTHER databases that write to this one with their definer's privileges.
--
-- Partial application: MySQL commits every GRANT and REVOKE at once, so the changes are not one
-- transaction. "Refused" and "Nothing changed" errors come before the first change. Any other error can
-- leave only some of the changes made: the user may lack new grants, or still have old, broader ones.
-- Treat the protection as missing until a call succeeds. Fix the cause and call it again; repeating it
-- is safe. Grants come before revokes, so a running application keeps its access.
--
-- Tested with MySQL 8.4.11 on Linux (image mysql:8.4) with lower_case_table_names = 0, and with
-- partial_revokes OFF (default) and ON. Other versions, MariaDB and managed services are untested: run
-- RuntimeGrantsMySqlTests against the same version before using it there.
--
-- Tests, for the isolated test server only: RuntimeGrantsMySqlTests, AdminAuditMySqlTests,
-- InventoryMigrationMySqlTests, InventoryStockCountMySqlTests and CheckoutMySqlTests.
-- =====================================================================================

DROP PROCEDURE IF EXISTS dharma_grant_runtime_privileges;

DELIMITER $$
CREATE PROCEDURE dharma_grant_runtime_privileges(IN p_database VARCHAR(64), IN p_user VARCHAR(32), IN p_host VARCHAR(255))
    SQL SECURITY INVOKER
BEGIN
    -- Protected tables, in lower case. Append-only: SELECT and INSERT. History: SELECT.
    DECLARE v_append_only VARCHAR(1000) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT 'admin_audit_events,auth_audit_events,inventory_movements,inventory_stock_counts,inventory_reservations,order_action_requests,order_status_history,order_idempotency_records,food_order_items,food_order_item_addons,food_order_contacts,food_order_events,food_payment_events,food_payment_notifications,pandit_verifications,pandit_verification_checks,pandit_creation_requests,pooja_events,pandit_schedule_events,pooja_booking_charges,pooja_booking_samagri,pooja_booking_events';
    DECLARE v_history VARCHAR(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '__efmigrationshistory';

    -- Binary collation: names are compared exactly, as MySQL compares them.
    DECLARE v_database VARCHAR(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT IF(@@lower_case_table_names = 0, p_database, LOWER(p_database));
    -- The same name for database-level GRANT and REVOKE, where _ and % are wildcards even inside backticks.
    -- With partial_revokes = ON they are not, and a backslash would be taken as part of the name.
    DECLARE v_database_exact VARCHAR(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT IF(@@GLOBAL.partial_revokes, v_database, REPLACE(REPLACE(v_database, '_', '\\_'), '%', '\\%'));
    DECLARE v_user VARCHAR(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT p_user;
    DECLARE v_host VARCHAR(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT LOWER(p_host);
    DECLARE v_grantee VARCHAR(600) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT CONCAT(QUOTE(v_user), '@', QUOTE(v_host));

    DECLARE v_final INT DEFAULT 0;      -- 0: check before the changes; 1: check after them
    DECLARE v_done INT DEFAULT 0;
    DECLARE v_count BIGINT;
    DECLARE v_found TEXT CHARACTER SET utf8mb4;
    DECLARE v_problems TEXT CHARACTER SET utf8mb4;
    DECLARE v_removed TEXT CHARACTER SET utf8mb4 DEFAULT '';
    DECLARE v_message TEXT CHARACTER SET utf8mb4;
    DECLARE v_statement TEXT CHARACTER SET utf8mb4;

    -- Everything that will be executed. Each privilege is revoked on its own, because MySQL refuses to
    -- revoke a list when the user lacks one of them. A table-level REVOKE also removes column grants.
    DECLARE v_statements CURSOR FOR
        SELECT s.statement FROM (
            SELECT 1 AS step, CONCAT('GRANT ', IF(FIND_IN_SET(LOWER(t.TABLE_NAME), v_append_only) > 0, 'INSERT', 'INSERT, UPDATE, DELETE'),
                             ' ON `', v_database, '`.`', REPLACE(t.TABLE_NAME, '`', '``'), '` TO ', v_grantee) AS statement
            FROM information_schema.TABLES t
            WHERE IF(@@lower_case_table_names = 0, t.TABLE_SCHEMA, LOWER(t.TABLE_SCHEMA)) = v_database
              AND t.TABLE_TYPE = 'BASE TABLE'
              AND FIND_IN_SET(LOWER(t.TABLE_NAME), v_history) = 0
            UNION ALL
            -- After the table grants: from here on MySQL uses this entry instead of an unescaped, broader one.
            SELECT 2, CONCAT('GRANT SELECT ON `', v_database_exact, '`.* TO ', v_grantee)
            UNION ALL
            -- d.Db is the name as it was granted. The unescaped one loses SELECT as well.
            SELECT 3, CONCAT('REVOKE ', p.name, ' ON `', d.Db, '`.* FROM ', v_grantee)
            FROM mysql.db d
            JOIN (SELECT 'SELECT' AS name UNION ALL SELECT 'INSERT' UNION ALL SELECT 'UPDATE' UNION ALL SELECT 'DELETE') p
            WHERE d.User = v_user AND d.Host = v_host AND d.Db IN (v_database, v_database_exact)
              AND (p.name <> 'SELECT' OR d.Db <> v_database_exact)
              AND 'Y' = CASE p.name WHEN 'SELECT' THEN d.Select_priv WHEN 'INSERT' THEN d.Insert_priv WHEN 'UPDATE' THEN d.Update_priv ELSE d.Delete_priv END
            UNION ALL
            SELECT 4, CONCAT('REVOKE ', p.name, ' ON `', v_database, '`.`', REPLACE(g.Table_name, '`', '``'), '` FROM ', v_grantee)
            FROM mysql.tables_priv g
            JOIN (SELECT 'INSERT' AS name UNION ALL SELECT 'UPDATE' UNION ALL SELECT 'DELETE') p
            WHERE g.User = v_user AND g.Host = v_host AND g.Db = v_database
              AND (FIND_IN_SET(p.name, g.Table_priv) > 0 OR FIND_IN_SET(p.name, g.Column_priv) > 0)
              AND (FIND_IN_SET(LOWER(g.Table_name), v_history) > 0
                   OR (FIND_IN_SET(LOWER(g.Table_name), v_append_only) > 0 AND p.name <> 'INSERT'))
        ) s
        ORDER BY s.step, s.statement;
    DECLARE CONTINUE HANDLER FOR NOT FOUND SET v_done = 1;

    IF COALESCE(p_database, '') = '' OR COALESCE(p_user, '') = '' OR COALESCE(p_host, '') = '' THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Database, user and host are required.';
    END IF;
    IF v_database NOT REGEXP '^[0-9A-Za-z_%$-]+$' OR LOWER(v_database) IN ('mysql', 'sys', 'information_schema', 'performance_schema') THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Not an application database name.';
    END IF;
    IF CHAR_LENGTH(v_database_exact) > 64 THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Nothing changed: the database name with escaped wildcards is longer than the 64 characters MySQL can store.';
    END IF;
    IF FIND_IN_SET('NO_BACKSLASH_ESCAPES', @@sql_mode) > 0 THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Install the procedure without sql_mode NO_BACKSLASH_ESCAPES; wildcard grants cannot be checked with it.';
    END IF;

    -- Every privilege table must be readable in full. Otherwise stop: a grant that cannot be seen is not a missing grant.
    BEGIN
        DECLARE EXIT HANDLER FOR SQLEXCEPTION
        BEGIN
            GET DIAGNOSTICS CONDITION 1 v_message = MESSAGE_TEXT;
            SET v_message = LEFT(CONCAT('Nothing changed: cannot read the mysql privilege tables. ', v_message), 128);
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = v_message;
        END;
        SELECT COUNT(*) INTO v_count FROM (SELECT * FROM mysql.user) x;
        SELECT COUNT(*) INTO v_count FROM (SELECT * FROM mysql.global_grants) x;
        SELECT COUNT(*) INTO v_count FROM (SELECT * FROM mysql.db) x;
        SELECT COUNT(*) INTO v_count FROM (SELECT * FROM mysql.tables_priv) x;
        SELECT COUNT(*) INTO v_count FROM (SELECT * FROM mysql.procs_priv) x;
        SELECT COUNT(*) INTO v_count FROM (SELECT * FROM mysql.proxies_priv) x;
        SELECT COUNT(*) INTO v_count FROM (SELECT * FROM mysql.role_edges) x;
    END;

    IF NOT EXISTS (SELECT 1 FROM mysql.user u WHERE u.User = v_user AND u.Host = v_host) THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Nothing changed: this user and host do not exist.';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM information_schema.SCHEMATA s
                   WHERE IF(@@lower_case_table_names = 0, s.SCHEMA_NAME, LOWER(s.SCHEMA_NAME)) = v_database) THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Nothing changed: the database does not exist or is not visible.';
    END IF;

    check_loop: LOOP
        SET v_problems = NULL;

        -- Global privileges (*.*). They apply to every table and cannot be narrowed.
        SELECT GROUP_CONCAT(CONCAT_WS(', ',
                   IF(u.Insert_priv = 'Y', 'INSERT', NULL), IF(u.Update_priv = 'Y', 'UPDATE', NULL), IF(u.Delete_priv = 'Y', 'DELETE', NULL),
                   IF(u.Create_priv = 'Y', 'CREATE', NULL), IF(u.Drop_priv = 'Y', 'DROP', NULL), IF(u.Alter_priv = 'Y', 'ALTER', NULL),
                   IF(u.Index_priv = 'Y', 'INDEX', NULL), IF(u.Grant_priv = 'Y', 'GRANT OPTION', NULL), IF(u.Super_priv = 'Y', 'SUPER', NULL),
                   IF(u.File_priv = 'Y', 'FILE', NULL), IF(u.Reload_priv = 'Y', 'RELOAD', NULL), IF(u.Shutdown_priv = 'Y', 'SHUTDOWN', NULL),
                   IF(u.Execute_priv = 'Y', 'EXECUTE', NULL), IF(u.Trigger_priv = 'Y', 'TRIGGER', NULL), IF(u.Event_priv = 'Y', 'EVENT', NULL),
                   IF(u.Create_view_priv = 'Y', 'CREATE VIEW', NULL), IF(u.Create_routine_priv = 'Y', 'CREATE ROUTINE', NULL),
                   IF(u.Alter_routine_priv = 'Y', 'ALTER ROUTINE', NULL), IF(u.Create_user_priv = 'Y', 'CREATE USER', NULL),
                   IF(u.Create_role_priv = 'Y', 'CREATE ROLE', NULL), IF(u.Drop_role_priv = 'Y', 'DROP ROLE', NULL),
                   IF(u.Create_tablespace_priv = 'Y', 'CREATE TABLESPACE', NULL), IF(u.Repl_slave_priv = 'Y', 'REPLICATION SLAVE', NULL)))
        INTO v_found FROM mysql.user u WHERE u.User = v_user AND u.Host = v_host;
        SET v_problems = NULLIF(CONCAT_WS('; ', v_problems, CONCAT('global (*.*) ', NULLIF(v_found, ''))), '');

        SELECT GROUP_CONCAT(g.PRIV ORDER BY g.PRIV SEPARATOR ', ') INTO v_found
        FROM mysql.global_grants g WHERE g.USER = v_user AND g.HOST = v_host;
        SET v_problems = NULLIF(CONCAT_WS('; ', v_problems, CONCAT('global dynamic ', v_found)), '');

        -- Roles and proxies: what they allow is decided elsewhere and can change at any time.
        SELECT GROUP_CONCAT(CONCAT(r.FROM_USER, '@', r.FROM_HOST) SEPARATOR ', ') INTO v_found
        FROM mysql.role_edges r WHERE r.TO_USER = v_user AND r.TO_HOST = v_host;
        SET v_problems = NULLIF(CONCAT_WS('; ', v_problems, CONCAT('role (cannot be verified) ', v_found)), '');
        SET v_problems = NULLIF(CONCAT_WS('; ', v_problems, CONCAT('mandatory_roles (cannot be verified) ', NULLIF(@@GLOBAL.mandatory_roles, ''))), '');

        SELECT GROUP_CONCAT(CONCAT(x.Proxied_user, '@', x.Proxied_host) SEPARATOR ', ') INTO v_found
        FROM mysql.proxies_priv x WHERE (x.User = v_user AND x.Host = v_host) OR x.User = '';
        SET v_problems = NULLIF(CONCAT_WS('; ', v_problems, CONCAT('PROXY ON ', v_found)), '');

        -- Routines run with their definer's privileges by default.
        SELECT GROUP_CONCAT(CONCAT(x.Db, '.', x.Routine_name) SEPARATOR ', ') INTO v_found
        FROM mysql.procs_priv x WHERE x.User = v_user;
        SET v_problems = NULLIF(CONCAT_WS('; ', v_problems, CONCAT('routine grant ', v_found)), '');

        -- Database-level grants that reach this database or the mysql schema. LIKE matches as MySQL does (% _ and \).
        -- Grants to the anonymous user, or to this user name at another host, can apply to this user too.
        -- An own grant on the unescaped name also covers other databases: none of it may stay.
        SELECT GROUP_CONCAT(CONCAT(y.privileges, ' ON `', y.Db, '`.*', IF(y.User = v_user AND y.Host = v_host, '', CONCAT(' TO ', y.User, '@', y.Host))) SEPARATOR '; ')
        INTO v_found
        FROM (SELECT d.Db, d.User, d.Host, CONCAT_WS(', ',
                     IF(d.Drop_priv = 'Y', 'DROP', NULL), IF(d.Alter_priv = 'Y', 'ALTER', NULL), IF(d.Create_priv = 'Y', 'CREATE', NULL),
                     IF(d.Index_priv = 'Y', 'INDEX', NULL), IF(d.Grant_priv = 'Y', 'GRANT OPTION', NULL), IF(d.Trigger_priv = 'Y', 'TRIGGER', NULL),
                     IF(d.Event_priv = 'Y', 'EVENT', NULL), IF(d.Execute_priv = 'Y', 'EXECUTE', NULL), IF(d.Create_view_priv = 'Y', 'CREATE VIEW', NULL),
                     IF(d.Create_routine_priv = 'Y', 'CREATE ROUTINE', NULL), IF(d.Alter_routine_priv = 'Y', 'ALTER ROUTINE', NULL),
                     IF(d.Insert_priv = 'Y' AND NOT c.removable, 'INSERT', NULL), IF(d.Update_priv = 'Y' AND NOT c.removable, 'UPDATE', NULL),
                     IF(d.Delete_priv = 'Y' AND NOT c.removable, 'DELETE', NULL),
                     IF(c.unescaped AND d.Select_priv = 'Y' AND NOT c.removable, 'SELECT', NULL), IF(c.unescaped AND d.Show_view_priv = 'Y', 'SHOW VIEW', NULL),
                     IF(c.unescaped AND d.References_priv = 'Y', 'REFERENCES', NULL), IF(c.unescaped AND d.Lock_tables_priv = 'Y', 'LOCK TABLES', NULL),
                     IF(c.unescaped AND d.Create_tmp_table_priv = 'Y', 'CREATE TEMPORARY TABLES', NULL)) AS privileges
              FROM mysql.db d
              JOIN LATERAL (SELECT v_final = 0 AND d.User = v_user AND d.Host = v_host AND d.Db IN (v_database, v_database_exact) AS removable,
                                   d.User = v_user AND d.Host = v_host AND d.Db = v_database AND v_database <> v_database_exact AS unescaped) c
              WHERE d.User IN (v_user, '') AND (v_database LIKE d.Db OR v_database = d.Db OR 'mysql' LIKE d.Db)) y
        WHERE y.privileges <> '';
        SET v_problems = NULLIF(CONCAT_WS('; ', v_problems, v_found), '');

        -- Grants on protected tables and on the mysql schema. Table_priv and Column_priv are bit sets:
        -- table:  1 SELECT, 2 INSERT, 4 UPDATE, 8 DELETE, 128 REFERENCES, 2048 SHOW VIEW; every other bit is refused.
        -- column: 1 SELECT, 2 INSERT, 4 UPDATE, 8 REFERENCES.
        -- Column_priv is what the user has on at least one column; MySQL ignores columns_priv rows without it.
        SELECT GROUP_CONCAT(CONCAT(CONCAT_WS(',', NULLIF(y.Table_priv, ''), CONCAT('columns:', NULLIF(y.Column_priv, ''))),
                                   ' ON `', y.Db, '`.`', y.Table_name, '`', IF(y.Host = v_host, '', CONCAT(' TO ', y.User, '@', y.Host))) SEPARATOR '; ')
        INTO v_found
        FROM (SELECT g.Db, g.Table_name, g.User, g.Host, g.Table_priv, g.Column_priv,
                     IF(v_final = 0 AND g.Host = v_host AND g.Db = v_database, 2 | 4 | 8, 0) AS removable_table,
                     IF(v_final = 0 AND g.Host = v_host AND g.Db = v_database, 2 | 4, 0) AS removable_column,
                     IF(g.Db = v_database AND FIND_IN_SET(LOWER(g.Table_name), v_append_only) > 0, 2, 0) AS may_insert
              FROM mysql.tables_priv g
              WHERE g.User = v_user
                AND (g.Db = 'mysql' OR (g.Db = v_database
                     AND (FIND_IN_SET(LOWER(g.Table_name), v_append_only) > 0 OR FIND_IN_SET(LOWER(g.Table_name), v_history) > 0)))) y
        WHERE ((y.Table_priv + 0) & ~(1 | 128 | 2048 | y.may_insert | y.removable_table)) <> 0
           OR ((y.Column_priv + 0) & ~(1 | 8 | y.may_insert | y.removable_column)) <> 0;
        SET v_problems = NULLIF(CONCAT_WS('; ', v_problems, v_found), '');

        -- Writing through a view uses the privileges of the view's definer.
        SELECT GROUP_CONCAT(CONCAT(CONCAT_WS(',', NULLIF(g.Table_priv, ''), CONCAT('columns:', NULLIF(g.Column_priv, ''))), ' ON view `', g.Table_name, '`') SEPARATOR '; ')
        INTO v_found
        FROM mysql.tables_priv g
        JOIN information_schema.TABLES t
          ON IF(@@lower_case_table_names = 0, t.TABLE_SCHEMA, LOWER(t.TABLE_SCHEMA)) = g.Db
         AND IF(@@lower_case_table_names = 0, t.TABLE_NAME, LOWER(t.TABLE_NAME)) = g.Table_name
        WHERE g.User = v_user AND g.Db = v_database AND t.TABLE_TYPE <> 'BASE TABLE'
          AND (((g.Table_priv + 0) & (2 | 4 | 8)) <> 0 OR ((g.Column_priv + 0) & (2 | 4)) <> 0);
        SET v_problems = NULLIF(CONCAT_WS('; ', v_problems, v_found), '');

        IF v_problems IS NOT NULL THEN
            -- The error message is limited to 128 characters; the result set shows everything.
            SELECT v_problems AS refused_because;
            SET v_message = LEFT(CONCAT(IF(v_final = 0, 'Refused, nothing changed. Revoke first: ', 'Verification failed. Still granted: '), v_problems), 128);
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = v_message;
        END IF;
        IF v_final = 1 THEN LEAVE check_loop; END IF;

        SET v_done = 0;
        OPEN v_statements;
        change_loop: LOOP
            FETCH v_statements INTO v_statement;
            IF v_done = 1 THEN LEAVE change_loop; END IF;
            SET @dharma_sql = v_statement;
            PREPARE dharma_statement FROM @dharma_sql; EXECUTE dharma_statement; DEALLOCATE PREPARE dharma_statement;
            IF v_statement LIKE 'REVOKE %' THEN SET v_removed = CONCAT(v_removed, v_statement, '; '); END IF;
        END LOOP;
        CLOSE v_statements;

        SET v_final = 1;
    END LOOP;

    SELECT v_grantee AS runtime_user, IF(v_removed = '', 'nothing', v_removed) AS removed;
END$$
DELIMITER ;
