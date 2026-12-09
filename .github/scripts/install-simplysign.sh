#!/bin/bash

# Install SimplySign Desktop - Clean MSI Installation

set -euo pipefail

REQUIRE_SHA256="${CERTUM_REQUIRE_SHA256:-0}"
for arg in "$@"; do
  case "$arg" in
    --require-sha256|--strict)
      REQUIRE_SHA256="1"
      ;;
  esac
done

CERTUM_INSTALLER_SHA256_TRIMMED="$(printf '%s' "${CERTUM_INSTALLER_SHA256:-}" | tr -d '[:space:]')"
if [ "$REQUIRE_SHA256" = "1" ]; then
  if [ -z "$CERTUM_INSTALLER_SHA256_TRIMMED" ]; then
    echo "❌ Release/strict mode requires CERTUM_INSTALLER_SHA256 to be configured (64-character hex SHA-256)." >&2
    exit 1
  fi
fi
if [ -n "$CERTUM_INSTALLER_SHA256_TRIMMED" ] && ! [[ "$CERTUM_INSTALLER_SHA256_TRIMMED" =~ ^[0-9a-fA-F]{64}$ ]]; then
  echo "❌ Invalid CERTUM_INSTALLER_SHA256 format (expected 64-character hex SHA-256)." >&2
  exit 1
fi
export CERTUM_REQUIRE_SHA256="$REQUIRE_SHA256"
export CERTUM_INSTALLER_SHA256="$CERTUM_INSTALLER_SHA256_TRIMMED"

echo "=== INSTALLING SIMPLYSIGN DESKTOP ==="
echo "Using proven installation method from successful testing..."

# Download SimplySign Desktop MSI
CERTUM_INSTALLER="SimplySignDesktop.msi"
CERTUM_INSTALLER_URL="https://files.certum.eu/software/SimplySignDesktop/Windows/9.4.3.90/SimplySignDesktop-9.4.3.90-64-bit-pl.msi"
echo "Downloading SimplySign Desktop MSI..."

if curl --fail --location \
  --retry 5 \
  --retry-delay 5 \
  --retry-all-errors \
  --connect-timeout 30 \
  --max-time 600 \
  "$CERTUM_INSTALLER_URL" \
  -o "$CERTUM_INSTALLER"; then
  echo "✅ Downloaded SimplySign Desktop MSI ($(ls -lh "$CERTUM_INSTALLER" | awk '{print $5}'))"
else
  echo "❌ Failed to download SimplySign Desktop"
  exit 1
fi

# Verify MSI Authenticode signature (and mandatory SHA-256 in release/strict mode) before elevation/installation
echo "Verifying SimplySign Desktop MSI integrity and Authenticode signature..."
powershell -NoProfile -ExecutionPolicy Bypass -Command "
  \$ErrorActionPreference = 'Stop'
  \$msi = (Resolve-Path '$CERTUM_INSTALLER').Path
  \$hash = (Get-FileHash -LiteralPath \$msi -Algorithm SHA256).Hash.ToLowerInvariant()
  Write-Host \"SimplySign MSI SHA256: \$hash\"
  \$requireSha = \$env:CERTUM_REQUIRE_SHA256 -eq '1'
  \$expected = if (\$env:CERTUM_INSTALLER_SHA256) { \$env:CERTUM_INSTALLER_SHA256.Trim().ToLowerInvariant() } else { '' }
  if (\$requireSha -and \$expected -notmatch '^[0-9a-f]{64}$') {
    throw 'Release/strict mode requires a valid 64-character hex CERTUM_INSTALLER_SHA256.'
  }
  if (\$expected) {
    if (\$expected -notmatch '^[0-9a-f]{64}$') { throw 'Invalid CERTUM_INSTALLER_SHA256 format.' }
    if (\$hash -ne \$expected) { throw \"SimplySign MSI SHA256 mismatch: expected \$expected, got \$hash\" }
  }
  \$sig = Get-AuthenticodeSignature -LiteralPath \$msi
  if (\$sig.Status -ne 'Valid') { throw \"Invalid Authenticode signature on SimplySign MSI: \$(\$sig.Status)\" }
  \$subject = \$sig.SignerCertificate.Subject
  if (\$subject -notmatch 'Asseco Data Systems|Certum') { throw \"Unexpected SimplySign MSI signer: \$subject\" }
  Write-Host \"✅ Verified Authenticode signature: \$subject\"
"

# Install with proven method (matching successful test)
echo "Installing SimplySign Desktop..."
echo "Full command: msiexec /i \"$CERTUM_INSTALLER\" /quiet /norestart /l*v install.log ALLUSERS=1 REBOOT=ReallySuppress"

# Check for administrative privileges (like the successful test)
ADMIN_RIGHTS=false
if powershell -Command "([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)" 2>/dev/null; then
  echo "✅ Running with administrative privileges"
  ADMIN_RIGHTS=true
else
  echo "⚠️ No explicit administrative privileges detected"
fi

# Use the exact method that worked: PowerShell with admin privileges
if [ "$ADMIN_RIGHTS" = true ]; then
  echo "Running MSI installation with administrator privileges..."
  powershell -Command "Start-Process -FilePath 'msiexec.exe' -ArgumentList '/i', '\"$CERTUM_INSTALLER\"', '/quiet', '/norestart', '/l*v', 'install.log', 'ALLUSERS=1', 'REBOOT=ReallySuppress' -Wait -NoNewWindow -PassThru" &
  INSTALL_PID=$!
else
  echo "Running MSI installation without explicit admin elevation..."
  timeout 300 msiexec /i "$CERTUM_INSTALLER" /quiet /norestart /l*v install.log ALLUSERS=1 REBOOT=ReallySuppress &
  INSTALL_PID=$!
fi

# Monitor with the same logic as successful test
echo "Monitoring installation progress..."
INSTALL_START_TIME=$(date +%s)
sleep 10

# Check if msiexec process is actually running (like successful test)
if kill -0 $INSTALL_PID 2>/dev/null; then
  echo "MSI installation process is running (PID: $INSTALL_PID)"
  
  # Monitor for up to 3 minutes with status updates
  for i in {1..18}; do
    sleep 10
    CURRENT_TIME=$(date +%s)
    ELAPSED=$((CURRENT_TIME - INSTALL_START_TIME))
    
    if kill -0 $INSTALL_PID 2>/dev/null; then
      echo "Installation still running after ${ELAPSED} seconds..."
      
      # Check log file growth
      if [ -f "install.log" ]; then
        LOG_SIZE=$(stat -c%s "install.log" 2>/dev/null || stat -f%z "install.log" 2>/dev/null || echo 0)
        echo "  Log file size: $LOG_SIZE bytes"
      fi
    else
      echo "MSI installation completed after ${ELAPSED} seconds"
      break
    fi
  done
  
  # Final wait if still running
  if kill -0 $INSTALL_PID 2>/dev/null; then
    echo "Installation taking longer, waiting for completion..."
    wait $INSTALL_PID 2>/dev/null || echo "Installation process ended"
  fi
else
  echo "MSI installation process ended quickly"
fi

# Quick success check using proven patterns
INSTALLATION_SUCCESSFUL=false
if [ -f "install.log" ]; then
  if grep -qi "Installation.*operation.*completed.*successfully\|Installation.*success.*or.*error.*status.*0\|MainEngineThread.*is.*returning.*0\|Windows.*Installer.*installed.*the.*product" install.log 2>/dev/null; then
    echo "✅ Installation successful (confirmed by log patterns)"
    INSTALLATION_SUCCESSFUL=true
  fi
fi

# Verify installation directory
INSTALL_PATH="/c/Program Files/Certum/SimplySign Desktop"
if [ -d "$INSTALL_PATH" ]; then
  echo "✅ SimplySign Desktop installed successfully"
  echo "✅ Virtual card emulation now active for code signing"
  INSTALLATION_SUCCESSFUL=true
  
  # Set output for GitHub Actions
  if [ -n "${GITHUB_OUTPUT:-}" ]; then
    echo "SIMPLYSIGN_PATH=$INSTALL_PATH" >> "$GITHUB_OUTPUT"
  fi
fi

if [ "$INSTALLATION_SUCCESSFUL" = false ]; then
  echo "❌ Installation verification failed"
  echo "Last 10 lines of install log:"
  tail -10 install.log 2>/dev/null || echo "No install log available"
  exit 1
fi

echo "🎉 SimplySign Desktop installation completed successfully!"
