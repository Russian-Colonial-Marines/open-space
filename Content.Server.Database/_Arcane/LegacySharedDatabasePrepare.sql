-- Arcane-Start
-- Keep legacy values while the new migrations recreate or remove their columns.
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261011201409_Achievements')
       OR EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261116000000_ArcaneJobAlternateTitles') THEN
        RAISE EXCEPTION 'Expected the old Arcane migration baseline before transition';
    END IF;
END $$;

-- Lock before the snapshots: a connection arriving after the activity check
-- must not be able to commit a write between a snapshot and destructive DDL.
LOCK TABLE player, profile, poll_seen, achievement_progress, rmc_discord_accounts,
    rmc_discord_account_roles, rmc_linked_accounts, rmc_patrons, rmc_patron_tiers,
    dbjob_alternate_title IN ACCESS EXCLUSIVE MODE NOWAIT;

CREATE TEMP TABLE legacy_profile ON COMMIT DROP AS TABLE profile;
CREATE TEMP TABLE legacy_player ON COMMIT DROP AS TABLE player;
CREATE TEMP TABLE legacy_poll_seen ON COMMIT DROP AS TABLE poll_seen;
CREATE TEMP TABLE legacy_achievement_progress ON COMMIT DROP AS TABLE achievement_progress;
CREATE TEMP TABLE legacy_discord_roles ON COMMIT DROP AS TABLE rmc_discord_account_roles;
CREATE TEMP TABLE legacy_discord_accounts ON COMMIT DROP AS TABLE rmc_discord_accounts;
CREATE TEMP TABLE legacy_poll_seen_sequence ON COMMIT DROP AS SELECT last_value, is_called FROM poll_seen_poll_seen_id_seq;
CREATE TEMP TABLE legacy_achievement_sequence ON COMMIT DROP AS SELECT last_value, is_called FROM achievement_progress_achievement_progress_id_seq;

-- The migrations below recreate these same columns and tables. Preserve their data first.
ALTER TABLE profile DROP COLUMN voice;
ALTER TABLE profile DROP COLUMN character_flavor_text;
ALTER TABLE profile DROP COLUMN tags_flavor_text;
ALTER TABLE profile DROP COLUMN links_flavor_text;
ALTER TABLE profile DROP COLUMN green_flavor_text;
ALTER TABLE profile DROP COLUMN yellow_flavor_text;
ALTER TABLE profile DROP COLUMN red_flavor_text;
ALTER TABLE profile DROP COLUMN ears_above_hair;
ALTER TABLE profile DROP COLUMN custom_species_name;
ALTER TABLE profile DROP COLUMN hair_gradient_data;
ALTER TABLE profile DROP COLUMN hair_gradient_enabled;
-- Open-Space-Edit-Start
-- ALTER TABLE profile DROP COLUMN erp_preference;
-- Open-Space-Edit-End
DROP TABLE poll_seen;
DROP TABLE achievement_progress;
DROP TABLE rmc_discord_account_roles;
ALTER TABLE rmc_discord_accounts DROP COLUMN roles_updated_at;

-- The original migration backfill still refers to the historical patron tier FK.
ALTER TABLE rmc_patrons ADD COLUMN tier_id integer;
UPDATE rmc_patrons AS patron SET tier_id = (
    SELECT tier.rmc_patron_tiers_id
    FROM rmc_linked_accounts AS linked
    JOIN legacy_discord_roles AS role ON role.discord_id = linked.discord_id
    JOIN rmc_patron_tiers AS tier ON tier.discord_role = role.role_id
    WHERE linked.player_id = patron.player_id
    ORDER BY tier.priority DESC, tier.rmc_patron_tiers_id
    LIMIT 1
);
-- A preference row can outlive its Discord tier. Keep it without granting access.
-- Arcane-End
