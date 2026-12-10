-- The release the user chose to skip: the check at the start tells nothing about it, a newer release is offered
-- again. Null when none is skipped.
ALTER TABLE BehaviorSettings ADD COLUMN SkippedUpdateVersion TEXT;
