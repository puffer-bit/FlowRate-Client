-- How long converted frames may wait for the encoder, in ms; 0 is the automatic time.
ALTER TABLE VideoSettings ADD COLUMN EncoderBufferMs INTEGER NOT NULL DEFAULT 0;
