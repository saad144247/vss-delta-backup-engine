#include "change_scanner.hpp"

#include <algorithm>
#include <filesystem>
#include <fstream>
#include <sstream>
#include <stdexcept>
#include <vector>

namespace fs = std::filesystem;

namespace backup_engine {

ChangeScanner::ChangeScanner(std::size_t block_size) : hasher_(block_size) {}

ScanSummary ChangeScanner::scan_and_diff(
    const std::string& root_directory,
    const BaselineBlockMap& baseline_hashes) const {
    const fs::path root_path(root_directory);
    if (!fs::exists(root_path) || !fs::is_directory(root_path)) {
        throw std::runtime_error("Snapshot or source directory does not exist: " + root_directory);
    }

    std::vector<fs::path> regular_files;
    for (const auto& entry : fs::recursive_directory_iterator(
             root_path, fs::directory_options::skip_permission_denied)) {
        if (entry.is_regular_file()) {
            regular_files.push_back(entry.path());
        }
    }

    std::sort(regular_files.begin(), regular_files.end());

    ScanSummary summary;
    std::ostringstream manifest_stream;

    for (const auto& full_path : regular_files) {
        const fs::path rel_path = fs::relative(full_path, root_path);
        std::string rel_str = rel_path.generic_string();

        FileDeltaRecord file_record;
        file_record.relative_path = rel_str;
        file_record.file_size_bytes = fs::file_size(full_path);

        auto blocks = hasher_.hash_file_blocks(full_path.string());
        const auto base_file_it = baseline_hashes.find(rel_str);

        for (auto& block : blocks) {
            bool is_changed = true;
            if (base_file_it != baseline_hashes.end()) {
                const auto base_block_it = base_file_it->second.find(block.block_index);
                if (base_block_it != base_file_it->second.end() &&
                    base_block_it->second == block.sha256_hex) {
                    is_changed = false;
                }
            }

            block.changed = is_changed;
            summary.total_blocks += 1;

            if (is_changed) {
                summary.changed_blocks += 1;
                summary.bytes_to_transfer += static_cast<std::uint64_t>(block.length);
            }

            manifest_stream << rel_str << ":" << block.block_index << ":" << block.sha256_hex << "\n";
            file_record.blocks.push_back(std::move(block));
        }

        summary.total_files += 1;
        summary.files.push_back(std::move(file_record));
    }

    summary.manifest_sha256 = hasher_.compute_string_sha256_hex(manifest_stream.str());
    return summary;
}

bool ChangeScanner::verify_file_against_blocks(
    const std::string& target_file_path,
    const std::vector<BlockDescriptor>& expected_blocks) const {
    const fs::path path(target_file_path);
    if (!fs::exists(path) || !fs::is_regular_file(path)) {
        return false;
    }

    const auto actual_blocks = hasher_.hash_file_blocks(target_file_path);
    if (actual_blocks.size() != expected_blocks.size()) {
        return false;
    }

    for (std::size_t i = 0; i < expected_blocks.size(); ++i) {
        if (actual_blocks[i].block_index != expected_blocks[i].block_index ||
            actual_blocks[i].offset != expected_blocks[i].offset ||
            actual_blocks[i].length != expected_blocks[i].length ||
            actual_blocks[i].sha256_hex != expected_blocks[i].sha256_hex) {
            return false;
        }
    }

    return true;
}

} // namespace backup_engine