CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL,
    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
);

START TRANSACTION;
CREATE TABLE devices (
    "Id" uuid NOT NULL,
    "UserId" character varying(64) NOT NULL,
    "Platform" integer NOT NULL,
    "Token" character varying(1024) NOT NULL,
    "P256dh" character varying(256),
    "Auth" character varying(256),
    "CreatedAtUtc" timestamp with time zone NOT NULL,
    "LastSeenAtUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_devices" PRIMARY KEY ("Id")
);

CREATE TABLE followers (
    "UserId" character varying(64) NOT NULL,
    "ShowId" uuid NOT NULL,
    CONSTRAINT "PK_followers" PRIMARY KEY ("ShowId", "UserId")
);

CREATE TABLE inbox (
    "Id" uuid NOT NULL,
    "UserId" character varying(64) NOT NULL,
    "Kind" integer NOT NULL,
    "Title" character varying(256) NOT NULL,
    "Body" character varying(1024) NOT NULL,
    "Link" character varying(256),
    "ShowId" uuid NOT NULL,
    "EpisodeId" uuid,
    "SourceEventId" uuid NOT NULL,
    "CreatedAtUtc" timestamp with time zone NOT NULL,
    "ReadAtUtc" timestamp with time zone,
    CONSTRAINT "PK_inbox" PRIMARY KEY ("Id")
);

CREATE TABLE integration_event_log (
    "EventId" uuid NOT NULL,
    "EventTypeName" character varying(512) NOT NULL,
    "Content" text NOT NULL,
    "CreatedAtUtc" timestamp with time zone NOT NULL,
    "State" integer NOT NULL,
    "TimesSent" integer NOT NULL,
    CONSTRAINT "PK_integration_event_log" PRIMARY KEY ("EventId")
);

CREATE TABLE preferences (
    "UserId" character varying(64) NOT NULL,
    "NewEpisodes" boolean NOT NULL,
    "NewSeasons" boolean NOT NULL,
    "StatusChanges" boolean NOT NULL,
    "PushEnabled" boolean NOT NULL,
    "WebPushEnabled" boolean NOT NULL,
    "EmailEnabled" boolean NOT NULL,
    "Email" character varying(256),
    "QuietHoursStart" time without time zone,
    "QuietHoursEnd" time without time zone,
    "TimeZone" character varying(64) NOT NULL,
    "UpdatedAtUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_preferences" PRIMARY KEY ("UserId")
);

CREATE TABLE processed_integration_events (
    "EventId" uuid NOT NULL,
    "Handler" character varying(256) NOT NULL,
    "ProcessedAtUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_processed_integration_events" PRIMARY KEY ("EventId", "Handler")
);

CREATE TABLE show_preferences (
    "UserId" character varying(64) NOT NULL,
    "ShowId" uuid NOT NULL,
    "Muted" boolean NOT NULL,
    CONSTRAINT "PK_show_preferences" PRIMARY KEY ("UserId", "ShowId")
);

CREATE TABLE deliveries (
    "Id" uuid NOT NULL,
    "InboxItemId" uuid NOT NULL,
    "UserId" character varying(64) NOT NULL,
    "Channel" integer NOT NULL,
    "Status" integer NOT NULL,
    "ScheduledForUtc" timestamp with time zone NOT NULL,
    "SentAtUtc" timestamp with time zone,
    "Attempts" integer NOT NULL,
    "LastError" character varying(1024),
    CONSTRAINT "PK_deliveries" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_deliveries_inbox_InboxItemId" FOREIGN KEY ("InboxItemId") REFERENCES inbox ("Id") ON DELETE CASCADE
);

CREATE INDEX "IX_deliveries_InboxItemId" ON deliveries ("InboxItemId");

CREATE INDEX "IX_deliveries_Status_ScheduledForUtc" ON deliveries ("Status", "ScheduledForUtc");

CREATE UNIQUE INDEX "IX_devices_Token" ON devices ("Token");

CREATE INDEX "IX_devices_UserId" ON devices ("UserId");

CREATE INDEX "IX_inbox_UserId_CreatedAtUtc" ON inbox ("UserId", "CreatedAtUtc");

CREATE UNIQUE INDEX "IX_inbox_UserId_SourceEventId" ON inbox ("UserId", "SourceEventId");

CREATE INDEX "IX_integration_event_log_State_CreatedAtUtc" ON integration_event_log ("State", "CreatedAtUtc");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261028155739_InitialCreate', '10.0.16');

COMMIT;

START TRANSACTION;
ALTER TABLE preferences ADD "DigestDay" integer NOT NULL DEFAULT 0;

ALTER TABLE preferences ADD "DigestHour" integer NOT NULL DEFAULT 9;

ALTER TABLE preferences ADD "LastDigestAtUtc" timestamp with time zone;

ALTER TABLE preferences ADD "WeeklyDigest" boolean NOT NULL DEFAULT FALSE;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261028155823_WeeklyDigest', '10.0.16');

COMMIT;

START TRANSACTION;
ALTER TABLE preferences ADD "SeasonVerdicts" boolean NOT NULL DEFAULT FALSE;

UPDATE preferences SET "SeasonVerdicts" = "NewSeasons";

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261107043942_SeasonVerdictPreference', '10.0.16');

COMMIT;

START TRANSACTION;
CREATE INDEX "IX_inbox_CreatedAtUtc" ON inbox ("CreatedAtUtc");

CREATE INDEX "IX_inbox_ReadAtUtc" ON inbox ("ReadAtUtc") WHERE "ReadAtUtc" IS NOT NULL;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261107115727_InboxRetentionIndexes', '10.0.16');

COMMIT;

START TRANSACTION;
DROP INDEX "IX_inbox_UserId_SourceEventId";

CREATE UNIQUE INDEX "IX_inbox_SourceEventId_UserId" ON inbox ("SourceEventId", "UserId");

CREATE INDEX "IX_deliveries_ScheduledForUtc" ON deliveries ("ScheduledForUtc") WHERE "Status" <> 0;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261107121308_InboxLookupIndexes', '10.0.16');

COMMIT;

START TRANSACTION;
ALTER TABLE preferences ADD "ProfileAsOfUtc" timestamp with time zone NOT NULL DEFAULT TIMESTAMPTZ '-infinity';

ALTER TABLE followers ADD "FollowedAtUtc" timestamp with time zone NOT NULL DEFAULT TIMESTAMPTZ '-infinity';

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261130130643_EventTimes', '10.0.16');

COMMIT;

START TRANSACTION;
CREATE TABLE erased_members (
    "Key" uuid NOT NULL,
    "ErasedAtUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_erased_members" PRIMARY KEY ("Key")
);

CREATE TABLE removals (
    "Key" uuid NOT NULL,
    "Kind" character varying(32) NOT NULL,
    "RemovedAtUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_removals" PRIMARY KEY ("Key", "Kind")
);

CREATE INDEX "IX_removals_RemovedAtUtc" ON removals ("RemovedAtUtc");

INSERT INTO erased_members ("Key", "ErasedAtUtc")
SELECT "EventId", "ProcessedAtUtc" FROM processed_integration_events WHERE "Handler" = 'erased-member'
ON CONFLICT DO NOTHING;
DELETE FROM processed_integration_events WHERE "Handler" = 'erased-member';

INSERT INTO removals ("Key", "Kind", "RemovedAtUtc")
SELECT "EventId", substring("Handler" from 9), "ProcessedAtUtc" FROM processed_integration_events WHERE "Handler" LIKE 'removed:%'
ON CONFLICT DO NOTHING;
DELETE FROM processed_integration_events WHERE "Handler" LIKE 'removed:%';

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261130171905_MemberRecords', '10.0.16');

COMMIT;

