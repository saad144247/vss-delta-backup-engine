#pragma once

#include <memory>
#include <string>

namespace backup_engine {

struct SnapshotHandle {
    std::string snapshot_id;
    std::string source_path;
    std::string mount_path;
    bool is_consistent{false};
    std::string backend_name;
};

class ISnapshotProvider {
public:
    virtual ~ISnapshotProvider() = default;

    virtual SnapshotHandle create_snapshot(const std::string& source_path) = 0;
    virtual void release_snapshot(const SnapshotHandle& handle) = 0;
};

std::unique_ptr<ISnapshotProvider> create_platform_snapshot_provider();

} // namespace backup_engine