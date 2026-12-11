-- H.264 High, each way on its own: sending it where the encoder and the server can, and watching streams in it.
ALTER TABLE VideoSettings ADD COLUMN IsH264HighEncodingEnabled INTEGER NOT NULL DEFAULT 1;
ALTER TABLE VideoSettings ADD COLUMN IsH264HighDecodingEnabled INTEGER NOT NULL DEFAULT 1;
