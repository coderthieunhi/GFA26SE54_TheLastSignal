-- ==============================================================================
-- THE LAST SIGNAL (FA26SE / GFA26SE54)
-- Authoritative Complete Relational Database Schema (PostgreSQL 16)
-- Includes V7 Metadata-Driven Dynamic Game Configuration & Audit Trail
-- ==============================================================================

CREATE EXTENSION IF NOT EXISTS "uuid-ossp";

-- ------------------------------------------------------------------------------
-- 1. USERS
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS users (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    username VARCHAR(64) NOT NULL UNIQUE,
    email VARCHAR(255) NOT NULL UNIQUE,
    password_hash VARCHAR(255) NOT NULL,
    role VARCHAR(32) NOT NULL,
    enabled BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS ix_users_username ON users (username);
CREATE INDEX IF NOT EXISTS ix_users_email ON users (email);

-- ------------------------------------------------------------------------------
-- 2. PLAYER_STATS
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS player_stats (
    user_id UUID PRIMARY KEY REFERENCES users (id) ON DELETE CASCADE,
    matches_played INTEGER NOT NULL DEFAULT 0,
    wins INTEGER NOT NULL DEFAULT 0,
    losses INTEGER NOT NULL DEFAULT 0,
    aborted_matches INTEGER NOT NULL DEFAULT 0,
    escapes INTEGER NOT NULL DEFAULT 0,
    machines_repaired INTEGER NOT NULL DEFAULT 0,
    teammates_revived INTEGER NOT NULL DEFAULT 0,
    times_incapacitated INTEGER NOT NULL DEFAULT 0,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- ------------------------------------------------------------------------------
-- 3. CHARACTER_ROLES & GAME_MAPS (Dynamic Domain Registries)
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS character_roles (
    code VARCHAR(30) PRIMARY KEY,
    side VARCHAR(20) NOT NULL CHECK (side IN ('SURVIVOR', 'SHADE')),
    display_name_vi VARCHAR(100) NOT NULL,
    display_name_en VARCHAR(100) NOT NULL,
    default_slot_index INTEGER NOT NULL,
    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    display_order INTEGER NOT NULL DEFAULT 0,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS game_maps (
    code VARCHAR(50) PRIMARY KEY,
    display_name VARCHAR(100) NOT NULL,
    unity_scene_name VARCHAR(150) NOT NULL,
    total_repair_stations INTEGER NOT NULL DEFAULT 9,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- ------------------------------------------------------------------------------
-- 4. CONFIG_CATEGORIES & CONFIG_DEFINITIONS (Metadata-Driven Game Parameters)
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS config_categories (
    code VARCHAR(50) PRIMARY KEY,
    name_vi VARCHAR(100) NOT NULL,
    name_en VARCHAR(100) NOT NULL,
    description_vi VARCHAR(255),
    display_order INTEGER NOT NULL DEFAULT 0,
    is_active BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE TABLE IF NOT EXISTS config_definitions (
    param_key VARCHAR(100) PRIMARY KEY,
    category_code VARCHAR(50) NOT NULL REFERENCES config_categories (code) ON DELETE RESTRICT,
    role_code VARCHAR(30) REFERENCES character_roles (code) ON DELETE SET NULL,
    unity_field VARCHAR(100) NOT NULL UNIQUE,
    data_type VARCHAR(20) NOT NULL CHECK (data_type IN ('INT', 'FLOAT', 'BOOLEAN', 'ENUM')),
    default_value VARCHAR(100) NOT NULL,
    min_value NUMERIC(12, 4),
    max_value NUMERIC(12, 4),
    step_value NUMERIC(12, 4),
    enum_options JSONB,
    unit VARCHAR(30),
    label_vi VARCHAR(120) NOT NULL,
    label_en VARCHAR(120) NOT NULL,
    description_vi TEXT,
    display_order INTEGER NOT NULL DEFAULT 0,
    is_editable BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE INDEX IF NOT EXISTS ix_config_definitions_category ON config_definitions (category_code, display_order);

-- ------------------------------------------------------------------------------
-- 5. BALANCE_CONFIGS & BALANCE_CONFIG_VALUES (Versioned Dynamic Configurations)
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS balance_configs (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    version_code VARCHAR(50) NOT NULL UNIQUE,
    summary_note VARCHAR(255),
    is_active BOOLEAN NOT NULL DEFAULT FALSE,
    compiled_unity_payload JSONB NOT NULL DEFAULT '{}'::jsonb,
    updated_by UUID REFERENCES users (id) ON DELETE SET NULL,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    activated_at TIMESTAMP WITH TIME ZONE
);

CREATE INDEX IF NOT EXISTS ix_balance_configs_is_active ON balance_configs (is_active);
CREATE UNIQUE INDEX IF NOT EXISTS ux_balance_configs_single_active
    ON balance_configs (is_active)
    WHERE is_active = TRUE;

CREATE TABLE IF NOT EXISTS balance_config_values (
    config_id UUID NOT NULL REFERENCES balance_configs (id) ON DELETE CASCADE,
    param_key VARCHAR(100) NOT NULL REFERENCES config_definitions (param_key) ON DELETE RESTRICT,
    param_value VARCHAR(100) NOT NULL,
    PRIMARY KEY (config_id, param_key)
);

CREATE INDEX IF NOT EXISTS ix_balance_config_values_config_id ON balance_config_values (config_id);

-- ------------------------------------------------------------------------------
-- 6. GAME_SESSIONS
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS game_sessions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    room_code VARCHAR(16) NOT NULL,
    map_code VARCHAR(50) REFERENCES game_maps (code) ON UPDATE CASCADE,
    map_name VARCHAR(100),
    balance_config_id UUID REFERENCES balance_configs (id) ON DELETE SET NULL,
    status VARCHAR(32) NOT NULL,
    server_host VARCHAR(64),
    server_port INTEGER,
    container_id VARCHAR(128),
    last_heartbeat_at TIMESTAMP WITH TIME ZONE,
    started_at TIMESTAMP WITH TIME ZONE,
    ended_at TIMESTAMP WITH TIME ZONE,
    outcome VARCHAR(32),
    ended_reason VARCHAR(255),
    server_secret_hash VARCHAR(255),
    result_idempotency_key VARCHAR(128),
    result_reported_at TIMESTAMP WITH TIME ZONE,
    duration_seconds INTEGER,
    chat_logs JSONB DEFAULT '[]'::jsonb,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_game_sessions_result_idempotency_key
    ON game_sessions (result_idempotency_key)
    WHERE result_idempotency_key IS NOT NULL;

CREATE INDEX IF NOT EXISTS ix_game_sessions_room_code ON game_sessions (room_code);
CREATE INDEX IF NOT EXISTS ix_game_sessions_status ON game_sessions (status);
CREATE INDEX IF NOT EXISTS ix_game_sessions_balance_config_id ON game_sessions (balance_config_id);

-- ------------------------------------------------------------------------------
-- 7. MATCH_PLAYERS
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS match_players (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    match_id UUID NOT NULL REFERENCES game_sessions (id) ON DELETE CASCADE,
    user_id UUID REFERENCES users (id) ON DELETE SET NULL,
    display_name VARCHAR(32),
    role VARCHAR(32) NOT NULL,
    slot_index INTEGER NOT NULL,
    character_role VARCHAR(30) REFERENCES character_roles (code) ON UPDATE CASCADE,
    join_token_hash VARCHAR(255) NOT NULL,
    token_expires_at TIMESTAMP WITH TIME ZONE NOT NULL,
    joined_at TIMESTAMP WITH TIME ZONE,
    machines_repaired INTEGER NOT NULL DEFAULT 0,
    teammates_revived INTEGER NOT NULL DEFAULT 0,
    incapacitated BOOLEAN,
    final_status VARCHAR(32),
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT ux_match_players_match_user UNIQUE (match_id, user_id)
);

CREATE INDEX IF NOT EXISTS ix_match_players_match_id ON match_players (match_id);
CREATE INDEX IF NOT EXISTS ix_match_players_user_id ON match_players (user_id);

-- ------------------------------------------------------------------------------
-- 8. SKINS & USER_SKINS
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS skins (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    code VARCHAR(50) NOT NULL UNIQUE,
    name VARCHAR(100) NOT NULL,
    character_role VARCHAR(30) NOT NULL REFERENCES character_roles (code) ON UPDATE CASCADE,
    price NUMERIC(12, 2) NOT NULL DEFAULT 0.00,
    image_url VARCHAR(255),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS ix_skins_character_role ON skins (character_role);
CREATE INDEX IF NOT EXISTS ix_skins_is_active ON skins (is_active);

CREATE TABLE IF NOT EXISTS user_skins (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id UUID NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    skin_id UUID NOT NULL REFERENCES skins (id) ON DELETE CASCADE,
    is_equipped BOOLEAN NOT NULL DEFAULT FALSE,
    acquired_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT ux_user_skins_user_skin UNIQUE (user_id, skin_id)
);

CREATE INDEX IF NOT EXISTS ix_user_skins_user_id ON user_skins (user_id);
CREATE INDEX IF NOT EXISTS ix_user_skins_skin_id ON user_skins (skin_id);

-- ------------------------------------------------------------------------------
-- 9. PAYMENT_TRANSACTIONS
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS payment_transactions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    transaction_code VARCHAR(64) NOT NULL UNIQUE,
    user_id UUID NOT NULL REFERENCES users (id) ON DELETE RESTRICT,
    skin_id UUID NOT NULL REFERENCES skins (id) ON DELETE RESTRICT,
    amount NUMERIC(12, 2) NOT NULL,
    currency VARCHAR(10) NOT NULL DEFAULT 'VND',
    payment_provider VARCHAR(50) NOT NULL DEFAULT 'VNPAY',
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING',
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    paid_at TIMESTAMP WITH TIME ZONE
);

CREATE INDEX IF NOT EXISTS ix_payment_transactions_user_id ON payment_transactions (user_id);
CREATE INDEX IF NOT EXISTS ix_payment_transactions_status ON payment_transactions (status);

-- ------------------------------------------------------------------------------
-- 10. BUG_REPORTS
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS bug_reports (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    reporter_id UUID NOT NULL REFERENCES users (id) ON DELETE RESTRICT,
    category VARCHAR(50) NOT NULL,
    severity VARCHAR(20) NOT NULL DEFAULT 'MEDIUM',
    title VARCHAR(200) NOT NULL,
    description TEXT NOT NULL,
    client_log TEXT,
    status VARCHAR(20) NOT NULL DEFAULT 'OPEN',
    admin_note TEXT,
    resolved_by UUID REFERENCES users (id) ON DELETE SET NULL,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    resolved_at TIMESTAMP WITH TIME ZONE
);

CREATE INDEX IF NOT EXISTS ix_bug_reports_reporter_id ON bug_reports (reporter_id);
CREATE INDEX IF NOT EXISTS ix_bug_reports_status ON bug_reports (status);

-- ------------------------------------------------------------------------------
-- 11. ADMIN_AUDIT_LOGS
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS admin_audit_logs (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    admin_id UUID REFERENCES users (id) ON DELETE SET NULL,
    admin_username VARCHAR(64),
    action_type VARCHAR(50) NOT NULL,
    target_type VARCHAR(50) NOT NULL,
    target_id VARCHAR(100),
    details JSONB NOT NULL DEFAULT '{}'::jsonb,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS ix_admin_audit_logs_created_at ON admin_audit_logs (created_at DESC);
CREATE INDEX IF NOT EXISTS ix_admin_audit_logs_action_type ON admin_audit_logs (action_type);
