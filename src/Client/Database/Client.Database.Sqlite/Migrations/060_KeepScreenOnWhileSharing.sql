-- Whether the display is kept on while the user shares the screen: its sleep ends the capture on macOS.
ALTER TABLE BehaviorSettings ADD COLUMN KeepScreenOnWhileSharing INTEGER NOT NULL DEFAULT 1;
