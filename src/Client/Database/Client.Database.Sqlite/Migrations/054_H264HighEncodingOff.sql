-- H.264 High is no longer sent by default: VideoToolbox stalls on it for up to a second at a time,
-- so a Mac watching the stream froze. Turning it back on is up to the user.
UPDATE VideoSettings SET IsH264HighEncodingEnabled = 0;
