-- The room for late frames is told in ms rather than in frames, which lasted half as long at 120 fps, and
-- follows the network by default (0). What was chosen in frames is not carried over.
ALTER TABLE VideoSettings ADD COLUMN PresentationBufferMs INTEGER NOT NULL DEFAULT 0;
ALTER TABLE VideoSettings DROP COLUMN PresentationBufferFrames;
