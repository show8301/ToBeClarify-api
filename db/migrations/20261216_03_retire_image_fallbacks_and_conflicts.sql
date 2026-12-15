-- Manual MariaDB 11.2 migration. Do not auto-apply or replay.
-- Deploy the disk-only API first. Verify all private images on the host
-- and confirm no non-NULL image blobs or legacy-only avatars remain.
-- Export schema, encrypted retired fields and the conflict archive before DDL.
-- Check dependencies, counts and surviving data hashes after each statement.
-- Statements commit independently. Stop on any error or unexpected drift.
-- The retired conflicts table retains every row and index for audit.
ALTER TABLE `tobeclarify`.`rankings` WAIT 5 DROP COLUMN `AVATAR_SNAPSHOT`, ALGORITHM=INSTANT, LOCK=NONE;
ALTER TABLE `tobeclarify`.`staff_reservations` WAIT 5 DROP COLUMN `STAFF_AVATAR_SNAPSHOT`, ALGORITHM=INSTANT, LOCK=NONE;
ALTER TABLE `tobeclarify`.`art_delivery_assets` WAIT 5 DROP COLUMN `FILE_BYTES`, ALGORITHM=INSTANT, LOCK=NONE;
ALTER TABLE `tobeclarify`.`guestbook_images` WAIT 5 DROP COLUMN `IMAGE_BYTES`, ALGORITHM=INSTANT, LOCK=NONE;
ALTER TABLE `tobeclarify`.`order_fulfillment_conflicts` WAIT 5 COMMENT='Retired 2026-12-16. Historical audit only. Current service conflicts are computed at request time.';
