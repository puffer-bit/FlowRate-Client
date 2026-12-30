-- The login of protocol 3 is gone, and with it the secrets it kept here. An account without a device logs in again.
ALTER TABLE SavedIdentities DROP COLUMN UserIdentity;
ALTER TABLE SavedIdentities DROP COLUMN AccountPassword;
ALTER TABLE SavedIdentities DROP COLUMN SessionToken;
