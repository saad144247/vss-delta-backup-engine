#include "block_hasher.hpp"
#include "change_scanner.hpp"
#include "snapshot_provider.hpp"

#include <cstdint>
#include <fstream>
#include <iostream>
#include <map>
#include <sstream>
#include <stdexcept>
#include <string>

namespace {

std::string json_escape(const std::string& s) {
    std::ostringstream o;
    for (char c : s) {
        switch (c) {
            case '"':  o << "\\\""; break;
            case '\\': o << "\\\\"; break;
            case '\b': o << "\\b"; break;
            case '\f': o << "\\f"; break;
            case '\n': o << "\\n"; break;
            case '\r': o << "\\r"; break;
            case '\t': o << "\\t"; break;
            default:
                if (static_cast<unsigned char>(c) < 0x20) {
                    o << "\\u00" << std::hex << static_cast<int>(static_cast<unsigned char>(c));
                } else {
                    o << c;
                }
        }
    }
    return o.str();
}

// Baseline file format (tab-separated):
// relative_path<TAB>block_index<TAB>sha256_hex
backup_engine::ChangeScanner::BaselineBlockMap load_baseline_tsv(const std::string& baseline_path) {
    backup_engine::ChangeScanner::BaselineBlockMap map;
    if (baseline_path.empty()) {
        return map;
    }

    std::ifstream in(baseline_path);
    if (!in.is_open()) {
        throw std::runtime_error("Unable to open baseline file: " + baseline_path);
    }

    std::string line;
    while (std::getline(in, line)) {
        if (line.empty()) continue;
        std::istringstream iss(line);
        std::string rel_path, idx_str, sha_hex;
        if (!std::getline(iss, rel_path, '\t')) continue;
        if (!std::getline(iss, idx_str, '\t')) continue;
        if (!std::getline(iss, sha_hex, '\t')) continue;

        const auto block_idx = static_cast<std::uint32_t>(std::stoul(idx_str));
        map[rel_path][block_idx] = sha_hex;
    }
    return map;
}

void print_usage() {
    std::cerr
        << "Usage:\n"
        << "  vss_delta_engine scan --source <dir> [--block-size <bytes>] [--baseline <tsv>] [--no-snapshot]\n"
        << "  vss_delta_engine verify --file <path> --block-index <idx> --offset <off> --length <len> --sha256 <hex> [--block-size <bytes>]\n";
}

} // namespace

int main(int argc, char* argv[]) {
    try {
        if (argc < 2) {
            print_usage();
            return 1;
        }

        const std::string command = argv[1];
        if (command == "scan") {
            std::string source_dir;
            std::string baseline_path;
            std::size_t block_size = backup_engine::BlockHasher::kDefaultBlockSize;
            bool use_snapshot = true;

            for (int i = 2; i < argc; ++i) {
                const std::string arg = argv[i];
                if (arg == "--source" && i + 1 < argc) {
                    source_dir = argv[++i];
                } else if (arg == "--baseline" && i + 1 < argc) {
                    baseline_path = argv[++i];
                } else if (arg == "--block-size" && i + 1 < argc) {
                    block_size = static_cast<std::size_t>(std::stoull(argv[++i]));
                } else if (arg == "--no-snapshot") {
                    use_snapshot = false;
                } else {
                    print_usage();
                    return 1;
                }
            }

            if (source_dir.empty()) {
                print_usage();
                return 1;
            }

            auto provider = backup_engine::create_platform_snapshot_provider();
            backup_engine::SnapshotHandle handle;
            std::string scan_root = source_dir;

            if (use_snapshot) {
                handle = provider->create_snapshot(source_dir);
                scan_root = handle.mount_path;
            } else {
                handle.snapshot_id = "direct-no-snapshot";
                handle.source_path = source_dir;
                handle.mount_path = source_dir;
                handle.is_consistent = false;
                handle.backend_name = "none";
            }

            backup_engine::ScanSummary summary;
            try {
                const auto baseline = load_baseline_tsv(baseline_path);
                backup_engine::ChangeScanner scanner(block_size);
                summary = scanner.scan_and_diff(scan_root, baseline);
            } catch (...) {
                if (use_snapshot) {
                    provider->release_snapshot(handle);
                }
                throw;
            }

            if (use_snapshot) {
                provider->release_snapshot(handle);
            }

            std::cout << "{\n";
            std::cout << "  \"snapshotId\": \"" << json_escape(handle.snapshot_id) << "\",\n";
            std::cout << "  \"backend\": \"" << json_escape(handle.backend_name) << "\",\n";
            std::cout << "  \"snapshotConsistent\": " << (handle.is_consistent ? "true" : "false") << ",\n";
            std::cout << "  \"blockSize\": " << block_size << ",\n";
            std::cout << "  \"totalFiles\": " << summary.total_files << ",\n";
            std::cout << "  \"totalBlocks\": " << summary.total_blocks << ",\n";
            std::cout << "  \"changedBlocks\": " << summary.changed_blocks << ",\n";
            std::cout << "  \"bytesToTransfer\": " << summary.bytes_to_transfer << ",\n";
            std::cout << "  \"manifestSha256\": \"" << json_escape(summary.manifest_sha256) << "\",\n";
            std::cout << "  \"files\": [\n";
            for (std::size_t f = 0; f < summary.files.size(); ++f) {
                const auto& file = summary.files[f];
                std::cout << "    {\n";
                std::cout << "      \"relativePath\": \"" << json_escape(file.relative_path) << "\",\n";
                std::cout << "      \"fileSizeBytes\": " << file.file_size_bytes << ",\n";
                std::cout << "      \"blocks\": [";
                for (std::size_t b = 0; b < file.blocks.size(); ++b) {
                    const auto& blk = file.blocks[b];
                    std::cout << "{\"blockIndex\":" << blk.block_index
                              << ",\"offset\":" << blk.offset
                              << ",\"length\":" << blk.length
                              << ",\"sha256\":\"" << json_escape(blk.sha256_hex) << "\""
                              << ",\"changed\":" << (blk.changed ? "true" : "false") << "}";
                    if (b + 1 < file.blocks.size()) std::cout << ",";
                }
                std::cout << "]\n";
                std::cout << "    }" << (f + 1 < summary.files.size() ? "," : "") << "\n";
            }
            std::cout << "  ]\n";
            std::cout << "}\n";
            return 0;
        }

        if (command == "verify") {
            std::string file_path;
            std::string expected_sha;
            std::uint32_t block_index = 0;
            std::uint64_t offset = 0;
            std::size_t length = 0;
            std::size_t block_size = backup_engine::BlockHasher::kDefaultBlockSize;

            for (int i = 2; i < argc; ++i) {
                const std::string arg = argv[i];
                if (arg == "--file" && i + 1 < argc) file_path = argv[++i];
                else if (arg == "--block-index" && i + 1 < argc) block_index = static_cast<std::uint32_t>(std::stoul(argv[++i]));
                else if (arg == "--offset" && i + 1 < argc) offset = static_cast<std::uint64_t>(std::stoull(argv[++i]));
                else if (arg == "--length" && i + 1 < argc) length = static_cast<std::size_t>(std::stoull(argv[++i]));
                else if (arg == "--sha256" && i + 1 < argc) expected_sha = argv[++i];
                else if (arg == "--block-size" && i + 1 < argc) block_size = static_cast<std::size_t>(std::stoull(argv[++i]));
                else {
                    print_usage();
                    return 1;
                }
            }

            if (file_path.empty() || expected_sha.empty() || length == 0) {
                print_usage();
                return 1;
            }

            backup_engine::BlockDescriptor expected;
            expected.block_index = block_index;
            expected.offset = offset;
            expected.length = length;
            expected.sha256_hex = expected_sha;

            backup_engine::ChangeScanner scanner(block_size);
            const bool ok = scanner.verify_file_against_blocks(file_path, {expected});
            std::cout << "{\"verified\":" << (ok ? "true" : "false") << "}\n";
            return ok ? 0 : 2;
        }

        print_usage();
        return 1;
    } catch (const std::exception& ex) {
        std::cerr << "{\"error\":\"" << json_escape(ex.what()) << "\"}\n";
        return 1;
    }
}