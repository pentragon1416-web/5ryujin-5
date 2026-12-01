CREATE SEQUENCE IF NOT EXISTS member_number_seq START WITH 1;

CREATE TABLE IF NOT EXISTS members (

    member_id varchar(8) PRIMARY KEY,

    nickname varchar(32) NOT NULL,

    pin_salt bytea NOT NULL,

    pin_hash bytea NOT NULL,

    pin_iterations integer NOT NULL,

    rating integer NOT NULL DEFAULT 1000 CHECK (rating >= 1000),

    wins integer NOT NULL DEFAULT 0 CHECK (wins >= 0),

    losses integer NOT NULL DEFAULT 0 CHECK (losses >= 0),

    games integer NOT NULL DEFAULT 0 CHECK (games >= 0),

    is_active boolean NOT NULL DEFAULT true,

    registered_at timestamptz NOT NULL DEFAULT now(),

    last_played_at timestamptz,

    anonymized_at timestamptz,

    CONSTRAINT members_member_id_format_check
        CHECK (member_id ~ '^M([0-9]{5}|[0-9]{7})$')

);

-- 旧形式（M + 7桁）の既存データを残したまま、
-- 新形式（M + 5桁）も保存できるように制約を更新する。
ALTER TABLE members
    DROP CONSTRAINT IF EXISTS members_member_id_check;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM pg_constraint
        WHERE conname = 'members_member_id_format_check'
          AND conrelid = 'members'::regclass
    ) THEN
        ALTER TABLE members
            ADD CONSTRAINT members_member_id_format_check
            CHECK (member_id ~ '^M([0-9]{5}|[0-9]{7})$');
    END IF;
END
$$;

ALTER TABLE members
    ADD COLUMN IF NOT EXISTS anonymized_at timestamptz NULL;


CREATE UNIQUE INDEX IF NOT EXISTS members_nickname_lower_uq

    ON members (lower(nickname));


CREATE TABLE IF NOT EXISTS auth_sessions (

    token_hash bytea PRIMARY KEY,

    member_id varchar(8) NOT NULL
        REFERENCES members(member_id)
        ON DELETE CASCADE
        ON UPDATE CASCADE,

    expires_at timestamptz NOT NULL,

    created_at timestamptz NOT NULL DEFAULT now(),

    hidden_at timestamptz NULL

);

CREATE INDEX IF NOT EXISTS auth_sessions_member_id_idx

    ON auth_sessions (member_id);


CREATE TABLE IF NOT EXISTS matches (

    match_id uuid PRIMARY KEY,

    room_number varchar(64) NOT NULL,

    game_level varchar(16) NOT NULL,

    turn_time integer NOT NULL CHECK (turn_time > 0),

    player1_id varchar(8)
        REFERENCES members(member_id)
        ON UPDATE CASCADE,

    player2_id varchar(8) NOT NULL
        REFERENCES members(member_id)
        ON UPDATE CASCADE,

    status varchar(16) NOT NULL DEFAULT 'waiting'
        CHECK (
            status IN (
                'waiting',
                'playing',
                'completed',
                'disputed',
                'cancelled'
            )
        ),

    winner varchar(8)
        CHECK (
            winner IN (
                'player1',
                'player2'
            )
        ),

    player1_report varchar(8)
        CHECK (
            player1_report IN (
                'player1',
                'player2'
            )
        ),

    player2_report varchar(8)
        CHECK (
            player2_report IN (
                'player1',
                'player2'
            )
        ),

    player1_record_hash varchar(128),

    player2_record_hash varchar(128),

    player1_rating_before integer,

    player1_rating_after integer,

    player2_rating_before integer,

    player2_rating_after integer,

    created_at timestamptz NOT NULL DEFAULT now(),

    started_at timestamptz,

    completed_at timestamptz

);

CREATE INDEX IF NOT EXISTS matches_status_idx
    ON matches (status);

CREATE INDEX IF NOT EXISTS matches_player1_idx
    ON matches (player1_id);

CREATE INDEX IF NOT EXISTS matches_player2_idx
    ON matches (player2_id);

CREATE UNIQUE INDEX IF NOT EXISTS matches_active_room_uq

    ON matches (room_number)

    WHERE status IN ('waiting', 'playing');


CREATE TABLE IF NOT EXISTS game_records (

    match_id uuid PRIMARY KEY
        REFERENCES matches(match_id)
        ON DELETE CASCADE,

    record_hash varchar(64) NOT NULL
        CHECK (record_hash ~ '^[a-f0-9]{64}$'),

    moves_json jsonb NOT NULL,

    move_count integer NOT NULL
        CHECK (move_count >= 0),

    created_at timestamptz NOT NULL DEFAULT now()

);

ALTER TABLE game_records
    ADD COLUMN IF NOT EXISTS hidden_at timestamptz NULL;

CREATE INDEX IF NOT EXISTS game_records_created_at_idx
    ON game_records (created_at DESC);


CREATE TABLE IF NOT EXISTS rating_history (

    history_id bigint
        GENERATED ALWAYS AS IDENTITY
        PRIMARY KEY,

    match_id uuid NOT NULL
        REFERENCES matches(match_id),

    member_id varchar(8) NOT NULL
        REFERENCES members(member_id)
        ON UPDATE CASCADE,

    rating_before integer NOT NULL,

    calculated_change integer NOT NULL,

    actual_change integer NOT NULL,

    rating_after integer NOT NULL
        CHECK (rating_after >= 1000),

    was_clamped boolean NOT NULL,

    created_at timestamptz NOT NULL DEFAULT now(),

    UNIQUE (match_id, member_id)

);


CREATE TABLE IF NOT EXISTS admin_audit_log (

    audit_id bigint
        GENERATED ALWAYS AS IDENTITY
        PRIMARY KEY,

    action varchar(64) NOT NULL,

    match_id uuid
        REFERENCES matches(match_id),

    reason varchar(500) NOT NULL,

    created_at timestamptz NOT NULL DEFAULT now()

);


-- Existing databases originally created these foreign keys without
-- ON UPDATE CASCADE. Recreate them so a member ID can be normalized
-- without breaking sessions, matches, or rating history.
ALTER TABLE auth_sessions
    DROP CONSTRAINT IF EXISTS auth_sessions_member_id_fkey;
ALTER TABLE auth_sessions
    ADD CONSTRAINT auth_sessions_member_id_fkey
    FOREIGN KEY (member_id) REFERENCES members(member_id)
    ON DELETE CASCADE ON UPDATE CASCADE;

ALTER TABLE matches
    DROP CONSTRAINT IF EXISTS matches_player1_id_fkey;
ALTER TABLE matches
    ADD CONSTRAINT matches_player1_id_fkey
    FOREIGN KEY (player1_id) REFERENCES members(member_id)
    ON UPDATE CASCADE;

ALTER TABLE matches
    DROP CONSTRAINT IF EXISTS matches_player2_id_fkey;
ALTER TABLE matches
    ADD CONSTRAINT matches_player2_id_fkey
    FOREIGN KEY (player2_id) REFERENCES members(member_id)
    ON UPDATE CASCADE;

ALTER TABLE rating_history
    DROP CONSTRAINT IF EXISTS rating_history_member_id_fkey;
ALTER TABLE rating_history
    ADD CONSTRAINT rating_history_member_id_fkey
    FOREIGN KEY (member_id) REFERENCES members(member_id)
    ON UPDATE CASCADE;

-- Convert legacy IDs such as M0000010 to M00010. IDs that cannot fit in
-- the new range, or whose normalized value is already in use, remain valid
-- legacy IDs for backward compatibility.
UPDATE members AS legacy
SET member_id =
    'M' || lpad(substring(legacy.member_id FROM 2)::integer::text, 5, '0')
WHERE legacy.member_id ~ '^M[0-9]{7}$'
  AND substring(legacy.member_id FROM 2)::integer BETWEEN 1 AND 99999
  AND NOT EXISTS (
      SELECT 1
      FROM members AS current_member
      WHERE current_member.member_id =
          'M' || lpad(
              substring(legacy.member_id FROM 2)::integer::text,
              5,
              '0')
  );

-- Keep new ID generation ahead of all normalized IDs, while preserving a
-- sequence value that may already be higher because members were deleted.
SELECT setval(
    'member_number_seq',
    CASE
        WHEN EXISTS (SELECT 1 FROM members)
            THEN GREATEST(
                (SELECT last_value FROM member_number_seq),
                COALESCE(
                    (
                        SELECT max(substring(member_id FROM 2)::integer)
                        FROM members
                        WHERE member_id ~ '^M[0-9]{5}$'
                    ),
                    1)
            )
        ELSE 1
    END,
    EXISTS (SELECT 1 FROM members)
);
