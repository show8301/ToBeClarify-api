-- MariaDB 11.2, DBA only, AFTER the compatible API is deployed and healthy.
-- Never replay. DDL commits per statement. Stop on the first error or drift.
-- Export SHOW CREATE TABLE and encrypted keys/values for all six fields first.
-- Require NULL throughout the five retired credential/schedule/reservation fields.
-- The staff-level flag is authoritative. Do not copy service flags to staff.
-- Compare counts and hashes of all surviving fields after each operation.
-- Restore the old schema and exported values before any old binary rollback.
ALTER TABLE `tobeclarify`.`customer_profiles` WAIT 5 DROP INDEX `UX_CUSTOMER_CREDENTIAL`, DROP COLUMN `CREDENTIAL_HASH`;
ALTER TABLE `tobeclarify`.`staff_schedules` WAIT 5 DROP CONSTRAINT `CK_STAFF_SCHEDULE_TIME_RANGE`, DROP COLUMN `STARTS_AT`, DROP COLUMN `ENDS_AT`, DROP COLUMN `NOTE`;
ALTER TABLE `tobeclarify`.`staff_reservations` WAIT 5 DROP COLUMN `NOTE`;
ALTER TABLE `tobeclarify`.`staff_services` WAIT 5 DROP COLUMN `IS_NOMINATABLE`;
