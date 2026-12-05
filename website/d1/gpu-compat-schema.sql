-- Cloudflare D1 schema for ExHyperV GPU-PV compatibility database (v5)
-- Separation of concerns:
--   1. gpu_identity     : Canonical hardware identity & locked directory name (anonymous POST cannot overwrite)
--   2. gpu_environment  : Immutable exact environment tuple (full driver, guest/host build, wddm, present adapter)
--   3. gpu_observation  : Append-only idempotent observations keyed by client event_id
--   4. name_vote        : 1 vote per source_group (IPv4 /32, IPv6 /64 HMAC) per 30-day epoch per GPU
--   5. outcome_support  : Independent source reproduction tracking per (env_id, outcome_hash)
--   6. daily_budget     : Atomic UTC-day D1 write & new-identity budget guard
-- Apply with: wrangler d1 execute exhyperv-gpu-compat --remote --file=./d1/gpu-compat-schema.sql

PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS gpu_identity (
  gpu_id TEXT PRIMARY KEY,
  bus_namespace TEXT NOT NULL CHECK (bus_namespace IN ('pci', 'acpi', 'wmi')),
  vendor_id TEXT NOT NULL DEFAULT '',
  device_id TEXT NOT NULL DEFAULT '',
  canonical_vendor TEXT NOT NULL,
  canonical_name TEXT NOT NULL DEFAULT '',
  authority_ref TEXT NOT NULL DEFAULT '',
  state TEXT NOT NULL DEFAULT 'pending' CHECK (state IN ('verified', 'community', 'pending', 'hidden')),
  created_at INTEGER NOT NULL,
  decided_at INTEGER NOT NULL DEFAULT 0
);

CREATE UNIQUE INDEX IF NOT EXISTS idx_gpu_identity_hw
  ON gpu_identity (bus_namespace, vendor_id, device_id)
  WHERE vendor_id != '' AND device_id != '';

CREATE INDEX IF NOT EXISTS idx_gpu_identity_state
  ON gpu_identity (state, decided_at DESC, gpu_id);

CREATE TABLE IF NOT EXISTS gpu_environment (
  env_id TEXT PRIMARY KEY,
  gpu_id TEXT NOT NULL REFERENCES gpu_identity(gpu_id),
  mode TEXT NOT NULL CHECK (mode IN ('gpupv', 'native')),
  device_status INTEGER NOT NULL DEFAULT 0 CHECK (device_status >= 0 AND device_status <= 999),
  guest_build TEXT NOT NULL DEFAULT '',
  host_build TEXT NOT NULL DEFAULT '',
  arch TEXT NOT NULL CHECK (arch IN ('X64', 'Arm64')),
  driver_version TEXT NOT NULL DEFAULT '',
  wddm TEXT NOT NULL DEFAULT '',
  present_adapter TEXT NOT NULL DEFAULT '',
  created_at INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_gpu_env_gpu
  ON gpu_environment (gpu_id, mode, created_at DESC);

CREATE TABLE IF NOT EXISTS gpu_observation (
  event_id TEXT PRIMARY KEY,
  payload_hash TEXT NOT NULL,
  gpu_id TEXT NOT NULL REFERENCES gpu_identity(gpu_id),
  env_id TEXT NOT NULL REFERENCES gpu_environment(env_id),
  reported_vendor TEXT NOT NULL,
  reported_name TEXT NOT NULL,
  probe_version INTEGER NOT NULL DEFAULT 5,
  directx TEXT NOT NULL,
  opengl TEXT NOT NULL,
  vulkan TEXT NOT NULL,
  decode TEXT NOT NULL,
  encode TEXT NOT NULL,
  compute TEXT NOT NULL,
  outcome_hash TEXT NOT NULL,
  source_group TEXT NOT NULL,
  asn INTEGER NOT NULL DEFAULT 0,
  received_at INTEGER NOT NULL,
  disposition TEXT NOT NULL DEFAULT 'accepted' CHECK (disposition IN ('accepted', 'pending', 'quarantined')),
  reason TEXT NOT NULL DEFAULT ''
);

CREATE INDEX IF NOT EXISTS idx_gpu_obs_gpu
  ON gpu_observation (gpu_id, received_at DESC);

CREATE INDEX IF NOT EXISTS idx_gpu_obs_env_outcome
  ON gpu_observation (env_id, outcome_hash, received_at DESC);

CREATE INDEX IF NOT EXISTS idx_gpu_obs_src_time
  ON gpu_observation (source_group, received_at DESC);

CREATE INDEX IF NOT EXISTS idx_gpu_obs_disp
  ON gpu_observation (disposition, received_at DESC);

CREATE TABLE IF NOT EXISTS name_vote (
  gpu_id TEXT NOT NULL REFERENCES gpu_identity(gpu_id),
  election_epoch INTEGER NOT NULL,
  source_group TEXT NOT NULL,
  candidate_norm TEXT NOT NULL,
  candidate_display TEXT NOT NULL,
  asn INTEGER NOT NULL DEFAULT 0,
  first_seen INTEGER NOT NULL,
  disputed INTEGER NOT NULL DEFAULT 0 CHECK (disputed IN (0, 1)),
  PRIMARY KEY (gpu_id, election_epoch, source_group)
);

CREATE INDEX IF NOT EXISTS idx_name_vote_tally
  ON name_vote (gpu_id, election_epoch, candidate_norm, disputed);

CREATE TABLE IF NOT EXISTS outcome_support (
  env_id TEXT NOT NULL REFERENCES gpu_environment(env_id),
  outcome_hash TEXT NOT NULL,
  epoch INTEGER NOT NULL,
  source_group TEXT NOT NULL,
  asn INTEGER NOT NULL DEFAULT 0,
  first_seen INTEGER NOT NULL,
  PRIMARY KEY (env_id, outcome_hash, epoch, source_group)
);

CREATE INDEX IF NOT EXISTS idx_outcome_support_env
  ON outcome_support (env_id, outcome_hash);

CREATE TABLE IF NOT EXISTS daily_budget (
  utc_day TEXT PRIMARY KEY,
  writes_used INTEGER NOT NULL DEFAULT 0,
  new_identities INTEGER NOT NULL DEFAULT 0,
  updated_at INTEGER NOT NULL
);

-- Seed verified hardware identities (never overwritten by anonymous reports)
INSERT OR IGNORE INTO gpu_identity (
  gpu_id, bus_namespace, vendor_id, device_id, canonical_vendor, canonical_name, authority_ref, state, created_at, decided_at
) VALUES
  ('acpi-4d4f4351-36334330', 'acpi', '4D4F4351', '36334330', 'Qualcomm', 'Qualcomm(R) Adreno(TM) X1-85 GPU', 'seed', 'verified', 1764777600, 1764777600);
