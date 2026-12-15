-- MariaDB 11.2 / DBA-only maintenance. Each DDL commits independently.
-- Require a verified export of target fields and SHOW CREATE TABLE before running.
-- Check that CREDENTIAL_VERSION = 1, both USER_TOKEN columns are NULL,
-- and CROSS_MIDNIGHT = 0 for all rows. Stop on drift or the first error.
-- Not part of the API startup or deployment. Do not rerun after partial DDL.
ALTER TABLE `tobeclarify`.`customer_profiles` WAIT 5 DROP COLUMN `CREDENTIAL_VERSION`, ALGORITHM=INSTANT, LOCK=NONE;
ALTER TABLE `tobeclarify`.`guestbook_comments` WAIT 5 DROP COLUMN `USER_TOKEN`, ALGORITHM=INSTANT, LOCK=NONE;
ALTER TABLE `tobeclarify`.`guestbook_replies` WAIT 5 DROP COLUMN `USER_TOKEN`, ALGORITHM=INSTANT, LOCK=NONE;
ALTER TABLE `tobeclarify`.`staff_duty_plans` WAIT 5 DROP COLUMN `CROSS_MIDNIGHT`, ALGORITHM=INSTANT, LOCK=NONE;
