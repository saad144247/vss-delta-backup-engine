#pragma once

#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

namespace backup_engine {

struct BlockDescriptor {
    std::uint32_t block_index{0};
    std::uint64_t offset{0};
    std::size_t length{0};
    std::string sha256_hex;
    bool changed{true};
};

class BlockHasher {
public:
    static constexpr std::size_t kDefaultBlockSize = 65536;

    explicit BlockHasher(std::size_t block_size = kDefaultBlockSize);

    std::string compute_sha256_hex(const std::uint8_t* data, std::size_t length) const;
    std::string compute_string_sha256_hex(const std::string& input) const;

    std::vector<BlockDescriptor> hash_file_blocks(const std::string& file_path) const;

    std::size_t block_size() const noexcept { return block_size_; }

private:
    std::size_t block_size_;
};

} // namespace backup_engine