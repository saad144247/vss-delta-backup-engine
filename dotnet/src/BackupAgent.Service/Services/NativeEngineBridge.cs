using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BackupAgent.Service.Models;

namespace BackupAgent.Service.Services;

public sealed class NativeEngineBridge
{
    private readonly string _engineBinaryPath;
    private readonly ILogger<NativeEngineBridge> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public NativeEngineBridge(IConfiguration configuration, ILogger<NativeEngineBridge> logger)
    {
        _engineBinaryPath = configuration["NativeEngine:BinaryPath"] ?? "/usr/local/bin/vss_delta_engine";
        _logger = logger;
    }

    public async Task<NativeScanOutputDto> RunDeltaScanAsync(
        string sourcePath,
        int blockSize,
        Dictionary<string, Dictionary<int, string>> baselineHashes,
        bool useSnapshot,
        CancellationToken ct = default)
    {
        string? tempBaselineFile = null;
        try
        {
            var args = new List<string>
            {
                "scan",
                "--source", sourcePath,
                "--block-size", blockSize.ToString()
            };

            if (baselineHashes.Count > 0)
            {
                tempBaselineFile = Path.Combine(Path.GetTempPath(), $"vss_delta_baseline_{Guid.NewGuid():N}.tsv");
                var sb = new StringBuilder();
                foreach (var fileEntry in baselineHashes)
                {
                    foreach (var blockEntry in fileEntry.Value)
                    {
                        sb.Append(fileEntry.Key)
                          .Append('\t')
                          .Append(blockEntry.Key)
                          .Append('\t')
                          .Append(blockEntry.Value)
                          .Append('\n');
                    }
                }
                await File.WriteAllTextAsync(tempBaselineFile, sb.ToString(), Encoding.UTF8, ct);
                args.Add("--baseline");
                args.Add(tempBaselineFile);
            }

            if (!useSnapshot)
            {
                args.Add("--no-snapshot");
            }

            var psi = new ProcessStartInfo
            {
                FileName = _engineBinaryPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var a in args)
            {
                psi.ArgumentList.Add(a);
            }

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to start native engine binary at {_engineBinaryPath}");

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);

            await proc.WaitForExitAsync(ct);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            if (proc.ExitCode != 0)
            {
                _logger.LogError("Native scan failed with code {Code}: {Stderr}", proc.ExitCode, stderr);
                throw new InvalidOperationException($"Native scan failed ({proc.ExitCode}): {stderr}");
            }

            var parsed = JsonSerializer.Deserialize<NativeScanOutputDto>(stdout, JsonOptions)
                ?? throw new InvalidOperationException("Failed to deserialize native scan JSON output");

            return parsed;
        }
        finally
        {
            if (tempBaselineFile is not null && File.Exists(tempBaselineFile))
            {
                try { File.Delete(tempBaselineFile); } catch { /* ignore cleanup error */ }
            }
        }
    }

    public async Task<bool> VerifyBlockAsync(
        string filePath,
        int blockIndex,
        long offset,
        int length,
        string expectedSha256,
        int blockSize,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _engineBinaryPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("verify");
        psi.ArgumentList.Add("--file");
        psi.ArgumentList.Add(filePath);
        psi.ArgumentList.Add("--block-index");
        psi.ArgumentList.Add(blockIndex.ToString());
        psi.ArgumentList.Add("--offset");
        psi.ArgumentList.Add(offset.ToString());
        psi.ArgumentList.Add("--length");
        psi.ArgumentList.Add(length.ToString());
        psi.ArgumentList.Add("--sha256");
        psi.ArgumentList.Add(expectedSha256);
        psi.ArgumentList.Add("--block-size");
        psi.ArgumentList.Add(blockSize.ToString());

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start native engine binary at {_engineBinaryPath}");

        await proc.WaitForExitAsync(ct);
        return proc.ExitCode == 0;
    }
}