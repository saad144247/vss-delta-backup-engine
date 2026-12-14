namespace BackupAgent.Service.Models;

public sealed record CreateBackupJobRequest(
    string JobName,
    string SourcePath,
    string TargetPath,
    int BlockSize = 65536,
    int IntervalSeconds = 3600,
    bool IsEnabled = true
);

public sealed record BackupJobRecord(
    Guid JobId,
    string JobName,
    string SourcePath,
    string TargetPath,
    int BlockSize,
    int IntervalSeconds,
    bool IsEnabled,
    DateTime CreatedAtUtc
);

public sealed record RestorePointRecord(
    Guid RestorePointId,
    Guid JobId,
    string SnapshotId,
    string SnapshotMountPath,
    string Status,
    long TotalFiles,
    long TotalBlocks,
    long ChangedBlocks,
    long BytesTransferred,
    string ManifestSha256,
    DateTime CreatedAtUtc,
    DateTime? VerifiedAtUtc
);

public sealed record FileBlockDeltaRecord(
    long DeltaId,
    Guid RestorePointId,
    string RelativePath,
    long FileSizeBytes,
    int BlockIndex,
    long BlockOffset,
    int BlockLength,
    string BlockSha256,
    bool WasChanged
);

public sealed record NativeBlockDto(
    int BlockIndex,
    long Offset,
    int Length,
    string Sha256,
    bool Changed
);

public sealed record NativeFileDeltaDto(
    string RelativePath,
    long FileSizeBytes,
    List<NativeBlockDto> Blocks
);

public sealed record NativeScanOutputDto(
    string SnapshotId,
    string Backend,
    bool SnapshotConsistent,
    int BlockSize,
    long TotalFiles,
    long TotalBlocks,
    long ChangedBlocks,
    long BytesToTransfer,
    string ManifestSha256,
    List<NativeFileDeltaDto> Files
);

public sealed record RestoreRequest(
    string OutputDirectory,
    bool VerifyAfterRestore = true
);

public sealed record RestoreResultResponse(
    Guid RestorePointId,
    string OutputDirectory,
    int FilesRestored,
    int BlocksWritten,
    bool IntegrityVerified
);