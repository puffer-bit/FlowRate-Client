-- Sounds made quieter while someone speaks: per group (media, interface sounds, system and other applications)
-- whether our speech and the speech of the others do it, and the part of the volume each takes away. Only the
-- media for the others is on by default. Excluded applications are process names, one per line.
CREATE TABLE AttenuationSettings (
    Id INTEGER NOT NULL PRIMARY KEY CHECK (Id = 1),
    MediaWhenISpeak INTEGER NOT NULL DEFAULT 0,
    MediaWhenISpeakAmount REAL NOT NULL DEFAULT 0.5,
    MediaWhenOthersSpeak INTEGER NOT NULL DEFAULT 1,
    MediaWhenOthersSpeakAmount REAL NOT NULL DEFAULT 0.5,
    UiSoundsWhenISpeak INTEGER NOT NULL DEFAULT 0,
    UiSoundsWhenISpeakAmount REAL NOT NULL DEFAULT 0.5,
    UiSoundsWhenOthersSpeak INTEGER NOT NULL DEFAULT 0,
    UiSoundsWhenOthersSpeakAmount REAL NOT NULL DEFAULT 0.5,
    SystemWhenISpeak INTEGER NOT NULL DEFAULT 0,
    SystemWhenISpeakAmount REAL NOT NULL DEFAULT 0.5,
    SystemWhenOthersSpeak INTEGER NOT NULL DEFAULT 0,
    SystemWhenOthersSpeakAmount REAL NOT NULL DEFAULT 0.5,
    ExcludedApps TEXT NOT NULL DEFAULT ''
) STRICT;
