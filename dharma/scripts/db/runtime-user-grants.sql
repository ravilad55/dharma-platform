-- =====================================================================================
-- Dharma: privileges of the runtime application database user
-- (Dharma.Api and Dharma.Admin.Api). Approved Phase 0 decision 1, 2026-12-14.
-- =====================================================================================
-- Rule: the runtime user can read and insert everywhere, but can NEVER update or delete
-- admin audit records (admin_audit_events). The application also refuses such changes
-- (DharmaDbContext append-only guard); this makes it a database guarantee as well.
--
-- Why a procedure: MySQL cannot subtract one table from a database-level grant
-- ("GRANT UPDATE ON dharma.*" always includes admin_audit_events). So UPDATE and DELETE
-- are granted table by table, for every table except the audit table.
--
-- How to use (DBA / deployment pipeline, with the migration or admin account, never with
-- the runtime user itself):
--   1. Run this file once to create the procedure (mysql client: `mysql ... < this-file`).
--   2. After EVERY migration run:
--        CALL dharma_grant_runtime_privileges('<database>', '<runtime user>', '<host>');
--      New tables get UPDATE/DELETE only when the procedure runs again.
--   3. The procedure finishes by checking the result and fails (SQLSTATE 45000) if the user
--      can still update or delete audit records through any grant.
--
-- Scope and safety:
--   * Database-level SELECT, INSERT (covers new tables and admin_audit_events).
--   * Table-level UPDATE, DELETE on every base table except admin_audit_events and
--     __EFMigrationsHistory (the runtime user never runs migrations).
--   * Removes database-level UPDATE / DELETE / ALL from the user, because those would
--     include the audit table. A global (*.*) UPDATE/DELETE grant cannot be fixed here:
--     the procedure reports it and stops.
--   * Grants nothing else: no DDL, no GRANT OPTION, no FILE, no PROCESS.
--   * Tested against the isolated test database by AdminAuditMySqlTests.
-- =====================================================================================

DROP PROCEDURE IF EXISTS dharma_grant_runtime_privileges;

DELIMITER $$
CREATE PROCEDURE dharma_grant_runtime_privileges(IN p_database VARCHAR(64), IN p_user VARCHAR(32), IN p_host VARCHAR(255))
BEGIN
    DECLARE v_done INT DEFAULT 0;
    DECLARE v_table VARCHAR(64);
    DECLARE v_grantee VARCHAR(300) DEFAULT CONCAT(QUOTE(p_user), '@', QUOTE(p_host));
    DECLARE v_tables CURSOR FOR
        SELECT TABLE_NAME FROM information_schema.TABLES
        WHERE TABLE_SCHEMA = p_database
          AND TABLE_TYPE = 'BASE TABLE'
          AND TABLE_NAME NOT IN ('admin_audit_events', '__EFMigrationsHistory');
    DECLARE CONTINUE HANDLER FOR NOT FOUND SET v_done = 1;

    IF p_database IS NULL OR p_database = '' OR p_user IS NULL OR p_user = '' THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Database and user are required.';
    END IF;

    -- A global grant would include the audit table and cannot be narrowed per database.
    IF EXISTS (SELECT 1 FROM information_schema.USER_PRIVILEGES
               WHERE GRANTEE = v_grantee AND PRIVILEGE_TYPE IN ('UPDATE', 'DELETE')) THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'The user has a global UPDATE/DELETE grant. Revoke it (ON *.*) first.';
    END IF;

    -- Remove database-level UPDATE / DELETE, which would include the audit table.
    IF EXISTS (SELECT 1 FROM information_schema.SCHEMA_PRIVILEGES
               WHERE GRANTEE = v_grantee AND TABLE_SCHEMA = p_database AND PRIVILEGE_TYPE = 'UPDATE') THEN
        SET @dharma_sql = CONCAT('REVOKE UPDATE ON `', p_database, '`.* FROM ', v_grantee);
        PREPARE dharma_statement FROM @dharma_sql; EXECUTE dharma_statement; DEALLOCATE PREPARE dharma_statement;
    END IF;
    IF EXISTS (SELECT 1 FROM information_schema.SCHEMA_PRIVILEGES
               WHERE GRANTEE = v_grantee AND TABLE_SCHEMA = p_database AND PRIVILEGE_TYPE = 'DELETE') THEN
        SET @dharma_sql = CONCAT('REVOKE DELETE ON `', p_database, '`.* FROM ', v_grantee);
        PREPARE dharma_statement FROM @dharma_sql; EXECUTE dharma_statement; DEALLOCATE PREPARE dharma_statement;
    END IF;
    -- A table-level grant on the audit table (from an earlier manual change) is removed too.
    IF EXISTS (SELECT 1 FROM information_schema.TABLE_PRIVILEGES
               WHERE GRANTEE = v_grantee AND TABLE_SCHEMA = p_database AND TABLE_NAME = 'admin_audit_events'
                 AND PRIVILEGE_TYPE IN ('UPDATE', 'DELETE')) THEN
        SET @dharma_sql = CONCAT('REVOKE UPDATE, DELETE ON `', p_database, '`.`admin_audit_events` FROM ', v_grantee);
        PREPARE dharma_statement FROM @dharma_sql; EXECUTE dharma_statement; DEALLOCATE PREPARE dharma_statement;
    END IF;

    SET @dharma_sql = CONCAT('GRANT SELECT, INSERT ON `', p_database, '`.* TO ', v_grantee);
    PREPARE dharma_statement FROM @dharma_sql; EXECUTE dharma_statement; DEALLOCATE PREPARE dharma_statement;

    OPEN v_tables;
    grant_loop: LOOP
        FETCH v_tables INTO v_table;
        IF v_done = 1 THEN LEAVE grant_loop; END IF;
        SET @dharma_sql = CONCAT('GRANT UPDATE, DELETE ON `', p_database, '`.`', v_table, '` TO ', v_grantee);
        PREPARE dharma_statement FROM @dharma_sql; EXECUTE dharma_statement; DEALLOCATE PREPARE dharma_statement;
    END LOOP;
    CLOSE v_tables;

    -- Verification: no grant at any level may allow UPDATE or DELETE on the audit table.
    IF EXISTS (SELECT 1 FROM information_schema.SCHEMA_PRIVILEGES
               WHERE GRANTEE = v_grantee AND TABLE_SCHEMA = p_database AND PRIVILEGE_TYPE IN ('UPDATE', 'DELETE'))
       OR EXISTS (SELECT 1 FROM information_schema.TABLE_PRIVILEGES
                  WHERE GRANTEE = v_grantee AND TABLE_SCHEMA = p_database AND TABLE_NAME = 'admin_audit_events'
                    AND PRIVILEGE_TYPE IN ('UPDATE', 'DELETE')) THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Verification failed: the user can still change admin_audit_events.';
    END IF;
END$$
DELIMITER ;
