#ifdef _WIN32

#include "snapshot_provider.hpp"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <objbase.h>
#include <vss.h>
#include <vswriter.h>
#include <vsbackup.h>

#include <chrono>
#include <filesystem>
#include <iomanip>
#include <sstream>
#include <stdexcept>

namespace fs = std::filesystem;

namespace backup_engine {

namespace {

std::wstring utf8_to_wstring(const std::string& str) {
    if (str.empty()) return {};
    const int size_needed = MultiByteToWideChar(CP_UTF8, 0, str.data(), static_cast<int>(str.size()), nullptr, 0);
    std::wstring result(size_needed, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, str.data(), static_cast<int>(str.size()), result.data(), size_needed);
    return result;
}

std::string wstring_to_utf8(const std::wstring& wstr) {
    if (wstr.empty()) return {};
    const int size_needed = WideCharToMultiByte(CP_UTF8, 0, wstr.data(), static_cast<int>(wstr.size()), nullptr, 0, nullptr, nullptr);
    std::string result(size_needed, '\0');
    WideCharToMultiByte(CP_UTF8, 0, wstr.data(), static_cast<int>(wstr.size()), result.data(), size_needed, nullptr, nullptr);
    return result;
}

std::string guid_to_string(const GUID& guid) {
    wchar_t buf[64]{};
    const int len = StringFromGUID2(guid, buf, 64);
    if (len <= 0) {
        return "{00000000-0000-0000-0000-000000000000}";
    }
    return wstring_to_utf8(std::wstring(buf));
}

} // namespace

class Win32VssSnapshotProvider final : public ISnapshotProvider {
public:
    Win32VssSnapshotProvider() {
        const HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        com_initialized_ = SUCCEEDED(hr);
    }

    ~Win32VssSnapshotProvider() override {
        if (com_initialized_) {
            CoUninitialize();
        }
    }

    SnapshotHandle create_snapshot(const std::string& source_path) override {
        const fs::path src(source_path);
        const std::wstring w_src = fs::canonical(src).wstring();
        wchar_t volume_path[MAX_PATH]{};
        if (!GetVolumePathNameW(w_src.c_str(), volume_path, MAX_PATH)) {
            throw std::runtime_error("GetVolumePathNameW failed for path: " + source_path);
        }

        IVssBackupComponents* vss = nullptr;
        HRESULT hr = CreateVssBackupComponents(&vss);
        if (FAILED(hr) || !vss) {
            throw std::runtime_error("CreateVssBackupComponents failed");
        }

        hr = vss->InitializeForBackup();
        if (FAILED(hr)) {
            vss->Release();
            throw std::runtime_error("IVssBackupComponents::InitializeForBackup failed");
        }

        hr = vss->SetContext(VSS_CTX_BACKUP);
        if (FAILED(hr)) {
            vss->Release();
            throw std::runtime_error("IVssBackupComponents::SetContext failed");
        }

        hr = vss->SetBackupState(false, false, VSS_BT_FULL, false);
        if (FAILED(hr)) {
            vss->Release();
            throw std::runtime_error("IVssBackupComponents::SetBackupState failed");
        }

        VSS_ID snapshot_set_id = GUID_NULL;
        hr = vss->StartSnapshotSet(&snapshot_set_id);
        if (FAILED(hr)) {
            vss->Release();
            throw std::runtime_error("IVssBackupComponents::StartSnapshotSet failed");
        }

        VSS_ID snapshot_id = GUID_NULL;
        hr = vss->AddToSnapshotSet(volume_path, GUID_NULL, &snapshot_id);
        if (FAILED(hr)) {
            vss->Release();
            throw std::runtime_error("IVssBackupComponents::AddToSnapshotSet failed");
        }

        IVssAsync* async_op = nullptr;
        hr = vss->DoSnapshotSet(&async_op);
        if (FAILED(hr) || !async_op) {
            vss->Release();
            throw std::runtime_error("IVssBackupComponents::DoSnapshotSet failed");
        }

        hr = async_op->Wait();
        async_op->Release();
        if (FAILED(hr)) {
            vss->Release();
            throw std::runtime_error("VSS DoSnapshotSet async wait failed");
        }

        VSS_SNAPSHOT_PROP props{};
        hr = vss->GetSnapshotProperties(snapshot_id, &props);
        if (FAILED(hr)) {
            vss->Release();
            throw std::runtime_error("IVssBackupComponents::GetSnapshotProperties failed");
        }

        const std::wstring device_object(props.m_pwszSnapshotDeviceObject);
        VssFreeSnapshotProperties(&props);
        vss->Release();

        const fs::path root_path = fs::canonical(src).root_path();
        const fs::path rel_subpath = fs::relative(fs::canonical(src), root_path);
        const std::wstring mount_full = device_object + L"\\" + rel_subpath.wstring();

        SnapshotHandle handle;
        handle.snapshot_id = guid_to_string(snapshot_id);
        handle.source_path = source_path;
        handle.mount_path = wstring_to_utf8(mount_full);
        handle.is_consistent = true;
        handle.backend_name = "win32-vss";
        return handle;
    }

    void release_snapshot(const SnapshotHandle& handle) override {
        if (handle.snapshot_id.empty()) {
            return;
        }
        IVssBackupComponents* vss = nullptr;
        if (FAILED(CreateVssBackupComponents(&vss)) || !vss) {
            return;
        }
        if (SUCCEEDED(vss->InitializeForBackup())) {
            GUID guid{};
            const std::wstring w_guid = utf8_to_wstring(handle.snapshot_id);
            if (SUCCEEDED(CLSIDFromString(w_guid.c_str(), &guid))) {
                LONG deleted_count = 0;
                VSS_ID failed_id = GUID_NULL;
                vss->DeleteSnapshots(guid, VSS_OBJECT_SNAPSHOT, TRUE, &deleted_count, &failed_id);
            }
        }
        vss->Release();
    }

private:
    bool com_initialized_{false};
};

std::unique_ptr<ISnapshotProvider> create_platform_snapshot_provider() {
    return std::make_unique<Win32VssSnapshotProvider>();
}

} // namespace backup_engine

#endif // _WIN32