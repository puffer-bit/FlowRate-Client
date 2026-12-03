-- The appearance settings as one JSON snapshot (Client.Core AppearanceSettings), themes of the user included.
-- NULL until the first save: the snapshot is then built from the columns of the older builds, which are left
-- as they are and no longer written
ALTER TABLE AppearanceSettings ADD COLUMN Snapshot TEXT NULL;
