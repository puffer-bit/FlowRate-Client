-- How each encoder coped with a screen share of a height and a rate the last time; the codec is recommended by it.
CREATE TABLE EncoderRuns (
    Encoder TEXT NOT NULL,
    Height INTEGER NOT NULL,
    Framerate INTEGER NOT NULL,
    MissedShare REAL NOT NULL,
    PRIMARY KEY (Encoder, Height, Framerate)
);
