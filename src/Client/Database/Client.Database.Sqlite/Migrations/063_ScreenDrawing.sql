-- Drawing of the viewers on the screens we share: off until the user lets them.
CREATE TABLE ScreenDrawingSettings (
    Id INTEGER NOT NULL PRIMARY KEY CHECK (Id = 1),
    CanViewersDraw INTEGER NOT NULL DEFAULT 0
) STRICT;

-- Who may not draw on them, until allowed again. The ids of the users mean something only on their server, and every
-- account of ours there has its own list.
CREATE TABLE ScreenDrawingBans (
    CoordinatorInstanceId TEXT NOT NULL,
    AccountUserId INTEGER NOT NULL,
    UserId INTEGER NOT NULL,
    PRIMARY KEY (CoordinatorInstanceId, AccountUserId, UserId)
) STRICT;
