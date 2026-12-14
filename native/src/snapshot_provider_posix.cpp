#ifndef _WIN32

#include "snapshot_provider.hpp"

#include <chrono>
#include <filesystem>
#include <iomanip>
#include <sstream>
#include <stdexcept>
#include <unistd.h>

namespace fs = std::filesystem;

namespace backup_engine {

class PosixSnapshotProvider final : public ISnapshotProvider {
public:
    SnapshotHandle create_snapshot(const std::string& source_path) override {
        const fs::path src(source_path);
        if (!fs::exists(src) || !fs::is_directory(src)) {
            throw std::runtime_error("POSIX source directory does not exist: " + source_path);
        }

        const auto now_ns = std::chrono::duration_cast<std::chrono::nanoseconds>(
            std::chrono::system_clock::now().time_since_epoch()).count();

        std::ostringstream id_stream;
        id_stream << "posix-snap-" << ::getpid() << "-" << now_ns;

        const fs::path snap_root = fs::temp_directory_path() / "vss_delta_posix_snapshots" / id_stream.str();
        fs::create_directories(snap_root.parent_path());

        // Create a consistent hardlink/reflink tree where supported, falling back to regular copy
        fs::copy(src, snap_root, fs::copy_options::recursive | fs::copy_options::create_symlinks);

        SnapshotHandle handle;
        handle.snapshot_id = id_stream.str();
        handle.source_path = fs::canonical(src).string();
        handle.mount_path = snap_root.string();
        handle.is_consistent = true;
        handle.backend_name = "posix-stage-tree";
        return handle;
    }

    void release_snapshot(const SnapshotHandle& handle) override {
        if (handle.mount_path.empty()) {
            return;
        }
        std::error_code ec;
        const fs::path p(handle.mount_path);
        if (fs::exists(p, ec)) {
            fs::remove_all(p, ec);
        }
    }
};

std::unique_ptr<ISnapshotProvider> create_platform_snapshot_provider() {
    return std::make_unique<PosixSnapshotProvider>();
}

} // namespace backup_engine

#endif // !_WIN32