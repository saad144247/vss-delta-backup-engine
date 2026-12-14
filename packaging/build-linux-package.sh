#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
BUILD_DIR="${REPO_ROOT}/build-linux"
PKG_ROOT="${REPO_ROOT}/dist/linux/pkgroot"
OUT_ARCHIVE="${REPO_ROOT}/dist/linux/vss-delta-backup-agent-linux-x64.tar.gz"

rm -rf "${BUILD_DIR}" "${PKG_ROOT}"
mkdir -p "${BUILD_DIR}" "${PKG_ROOT}/usr/local/bin" "${PKG_ROOT}/opt/vss-delta-agent" "${PKG_ROOT}/etc/systemd/system" "${PKG_ROOT}/var/lib/vss-delta-engine"

# 1. Build C++ engine
cmake -S "${REPO_ROOT}" -B "${BUILD_DIR}" -DCMAKE_BUILD_TYPE=Release
cmake --build "${BUILD_DIR}" -j"$(nproc)"
cp "${BUILD_DIR}/vss_delta_engine" "${PKG_ROOT}/usr/local/bin/vss_delta_engine"
chmod 0755 "${PKG_ROOT}/usr/local/bin/vss_delta_engine"

# 2. Publish .NET 8 service
dotnet publish "${REPO_ROOT}/dotnet/src/BackupAgent.Service/BackupAgent.Service.csproj" \
    -c Release \
    -r linux-x64 \
    --self-contained true \
    -o "${PKG_ROOT}/opt/vss-delta-agent"

# 3. Install systemd unit
cp "${SCRIPT_DIR}/backup-agent.service" "${PKG_ROOT}/etc/systemd/system/backup-agent.service"

mkdir -p "$(dirname "${OUT_ARCHIVE}")"
tar -C "${PKG_ROOT}" -czf "${OUT_ARCHIVE}" .
echo "Packaged Linux artifact: ${OUT_ARCHIVE}"