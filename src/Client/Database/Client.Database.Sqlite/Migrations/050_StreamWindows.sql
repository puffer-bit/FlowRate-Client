-- Streams nobody sees: seconds a hidden stream is still decoded before its decoder is let go, 0 for as long
-- as it is hidden. Picture in picture: whether the watched stream goes into it when the session is left
-- for another page, off by default.
ALTER TABLE BehaviorSettings ADD COLUMN HiddenStreamDecodeStopSeconds INTEGER NOT NULL DEFAULT 60;
ALTER TABLE BehaviorSettings ADD COLUMN IsAutoPictureInPictureEnabled INTEGER NOT NULL DEFAULT 0;
