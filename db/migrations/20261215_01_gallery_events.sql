-- Additive MariaDB migration. NULL keeps the original paragraph-based report.
ALTER TABLE `GALLERY_ALBUMS`
    ADD COLUMN IF NOT EXISTS `EVENT_CONTENT` JSON NULL;

-- Existing carousel copy stays custom. Bits: title 1, summary 2, time 4, image 8.
ALTER TABLE `HOME_EVENT_CAROUSELS`
    ADD COLUMN IF NOT EXISTS `CUSTOM_FIELDS` TINYINT UNSIGNED NOT NULL DEFAULT 15;
