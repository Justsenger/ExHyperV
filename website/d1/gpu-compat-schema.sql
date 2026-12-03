-- Cloudflare D1 schema for ExHyperV GPU-PV compatibility database (v4)
-- Primary grouping key: gpu_key = pci-<vendor_id>-<device_id> (4-8 hex PCI/ACPI IDs)
-- Config-level aggregation key: (gpu_key, config_hash)
-- Apply with: wrangler d1 execute exhyperv-gpu-compat --file=./d1/gpu-compat-schema.sql

CREATE TABLE IF NOT EXISTS gpu_reports (
  id TEXT PRIMARY KEY,
  gpu_key TEXT NOT NULL,
  config_hash TEXT NOT NULL,
  vendor TEXT NOT NULL,
  vendor_id TEXT NOT NULL,
  device_id TEXT NOT NULL,
  model TEXT NOT NULL,
  device_status INTEGER NOT NULL DEFAULT 0,
  is_gpupv INTEGER NOT NULL DEFAULT 0,
  present_adapter TEXT NOT NULL DEFAULT '',
  driver_version TEXT NOT NULL DEFAULT '',
  wddm TEXT NOT NULL DEFAULT '',
  os_build TEXT NOT NULL DEFAULT '',
  host_build TEXT NOT NULL DEFAULT '',
  arch TEXT NOT NULL DEFAULT '',
  directx TEXT NOT NULL DEFAULT '',
  opengl TEXT NOT NULL DEFAULT '',
  vulkan TEXT NOT NULL DEFAULT '',
  decode TEXT NOT NULL DEFAULT '',
  encode TEXT NOT NULL DEFAULT '',
  compute TEXT NOT NULL DEFAULT '',
  ip_hash TEXT NOT NULL,
  created_at INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_gpu_reports_key ON gpu_reports (gpu_key, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_gpu_reports_ip_time ON gpu_reports (ip_hash, created_at DESC);
CREATE UNIQUE INDEX IF NOT EXISTS idx_gpu_reports_dedup ON gpu_reports (ip_hash, gpu_key, config_hash);

CREATE TABLE IF NOT EXISTS gpu_configs (
  gpu_key TEXT NOT NULL,
  config_hash TEXT NOT NULL,
  device_status INTEGER NOT NULL DEFAULT 0,
  is_gpupv INTEGER NOT NULL DEFAULT 0,
  present_adapter TEXT NOT NULL DEFAULT '',
  driver_version TEXT NOT NULL DEFAULT '',
  wddm TEXT NOT NULL DEFAULT '',
  os_build TEXT NOT NULL DEFAULT '',
  host_build TEXT NOT NULL DEFAULT '',
  arch TEXT NOT NULL DEFAULT '',
  directx TEXT NOT NULL DEFAULT '',
  opengl TEXT NOT NULL DEFAULT '',
  vulkan TEXT NOT NULL DEFAULT '',
  decode TEXT NOT NULL DEFAULT '',
  encode TEXT NOT NULL DEFAULT '',
  compute TEXT NOT NULL DEFAULT '',
  sample_count INTEGER NOT NULL DEFAULT 1,
  last_seen_at INTEGER NOT NULL,
  PRIMARY KEY (gpu_key, config_hash)
);

CREATE INDEX IF NOT EXISTS idx_gpu_configs_key ON gpu_configs (gpu_key, is_gpupv DESC, sample_count DESC, last_seen_at DESC);

CREATE TABLE IF NOT EXISTS gpu_models (
  gpu_key TEXT PRIMARY KEY,
  vendor TEXT NOT NULL,
  vendor_id TEXT NOT NULL,
  device_id TEXT NOT NULL,
  model TEXT NOT NULL,
  gpupv_samples INTEGER NOT NULL DEFAULT 0,
  native_samples INTEGER NOT NULL DEFAULT 0,
  total_samples INTEGER NOT NULL DEFAULT 0,
  updated_at INTEGER NOT NULL
);
