-- The codec a screen and a camera are sent in, by its name; NULL leaves the choice to the application.
ALTER TABLE ScreenShareSettings ADD COLUMN Codec TEXT;
ALTER TABLE ScreenShareSettings ADD COLUMN IsRtxEnabled INTEGER NOT NULL DEFAULT 1;
ALTER TABLE CameraPreferences ADD COLUMN Codec TEXT;
ALTER TABLE CameraPreferences ADD COLUMN IsRtxEnabled INTEGER NOT NULL DEFAULT 1;
