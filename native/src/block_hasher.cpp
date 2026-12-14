#include "block_hasher.hpp"

#include <openssl/evp.h>

#include <fstream>
#include <iomanip>
#include <sstream>
#include <stdexcept>

namespace backup_engine {

BlockHasher::BlockHasher(std::size_t block_size) : block_size_(block_size) {
    if (block_size_ < 4096) {
        throw std::invalid_argument("Block size must be at least 4096 bytes");
    }
}

std::string BlockHasher::compute_sha256_hex(const std::uint8_t* data, std::size_t length) const {
    EVP_MD_CTX* ctx = EVP_MD_CTX_new();
    if (!ctx) {
        throw std::runtime_error("Failed to allocate OpenSSL EVP_MD_CTX");
    }

    unsigned char digest[EVP_MAX_MD_SIZE];
    unsigned int digest_len = 0;

    if (EVP_DigestInit_ex(ctx, EVP_sha256(), nullptr) != 1 ||
        EVP_DigestUpdate(ctx, data, length) != 1 ||
        EVP_DigestFinal_ex(ctx, digest, &digest_len) != 1) {
        EVP_MD_CTX_free(ctx);
        throw std::runtime_error("OpenSSL SHA-256 digest computation failed");
    }

    EVP_MD_CTX_free(ctx);

    std::ostringstream oss;
    oss << std::hex << std::setfill('0');
    for (unsigned int i = 0; i < digest_len; ++i) {
        oss << std::setw(2) << static_cast<unsigned int>(digest[i]);
    }
    return oss.str();
}

std::string BlockHasher::compute_string_sha256_hex(const std::string& input) const {
    return compute_sha256_hex(
        reinterpret_cast<const std::uint8_t*>(input.data()),
        input.size());
}

std::vector<BlockDescriptor> BlockHasher::hash_file_blocks(const std::string& file_path) const {
    std::ifstream file(file_path, std::ios::binary);
    if (!file.is_open()) {
        throw std::runtime_error("Unable to open file for block hashing: " + file_path);
    }

    std::vector<BlockDescriptor> blocks;
    std::vector<std::uint8_t> buffer(block_size_);
    std::uint32_t block_index = 0;
    std::uint64_t current_offset = 0;

    while (file.good()) {
        file.read(reinterpret_cast<char*>(buffer.data()), static_cast<std::streamsize>(block_size_));
        const std::streamsize bytes_read = file.gcount();
        if (bytes_read <= 0) {
            break;
        }

        const auto len = static_cast<std::size_t>(bytes_read);
        BlockDescriptor desc;
        desc.block_index = block_index++;
        desc.offset = current_offset;
        desc.length = len;
        desc.sha256_hex = compute_sha256_hex(buffer.data(), len);
        desc.changed = true;

        blocks.push_back(std::move(desc));
        current_offset += static_cast<std::uint64_t>(len);
    }

    return blocks;
}

} // namespace backup_engine