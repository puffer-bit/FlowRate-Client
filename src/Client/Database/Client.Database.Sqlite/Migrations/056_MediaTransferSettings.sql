-- How streams are received and lost packets are made up for, which every room used to say for all in it.
-- A buffer of 0 is the automatic one.
CREATE TABLE MediaTransferSettings (
    Id INTEGER PRIMARY KEY CHECK (Id = 1),
    IsVideoNackEnabled INTEGER NOT NULL,
    IsAudioNackEnabled INTEGER NOT NULL,
    VideoBufferMs INTEGER NOT NULL,
    VoiceBufferMs INTEGER NOT NULL,
    KeyFrameRequestDelayMs INTEGER NOT NULL,
    IsFecEnabled INTEGER NOT NULL,
    IsVoiceDtxEnabled INTEGER NOT NULL
);
