#pragma once

#include "block_hasher.hpp"

#include <cstdint>
#include <map>
#include <string>
#include <vector>

namespace backup_engine {

struct FileDeltaRecord {
    std::string relative_path;
    std::uint64_t file_size_bytes{0};
    std::vector<BlockDescriptor> blocks;
};

struct ScanSummary {
    std::uint64_t total_files{0};
    std::uint64_t total_blocks{0};
    std::uint64_t changed_blocks{0};
    std::uint64_t bytes_to_transfer{0};
    std::string manifest_sha256;
    std::vector<FileDeltaRecord> files;
};

class ChangeScanner {
public:
    explicit ChangeScanner(std::size_t block_size = BlockHasher::kDefaultBlockSize);

    // Maps relative_path -> (block_index -> sha256_hex) from previous restore point
    using BaselineBlockMap = std::map<std::string, std::map<std::uint32_t, std::string>>;

    ScanSummary scan_and_diff(
        const std::string& root_directory,
        const BaselineBlockMap& baseline_hashes) const;

    bool verify_file_against_blocks(
        const std::string& target_file_path,
        const std::vector<BlockDescriptor>& expected_blocks) const;

private:
    BlockHasher hasher_;
};

} // namespace backup_engine