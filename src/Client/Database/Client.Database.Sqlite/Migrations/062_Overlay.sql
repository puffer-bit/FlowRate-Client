-- The overlay over the other applications: off until the user asks for it. The corners are OverlayCorner, the scale of 1
-- is the usual size.
CREATE TABLE OverlaySettings (
    Id INTEGER NOT NULL PRIMARY KEY CHECK (Id = 1),
    IsEnabled INTEGER NOT NULL DEFAULT 0,
    ShowsMembers INTEGER NOT NULL DEFAULT 1,
    MembersCorner INTEGER NOT NULL DEFAULT 0,
    ShowsNotifications INTEGER NOT NULL DEFAULT 1,
    NotificationsCorner INTEGER NOT NULL DEFAULT 3,
    Scale REAL NOT NULL DEFAULT 1
) STRICT;
