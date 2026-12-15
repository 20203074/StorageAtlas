using System.Buffers;
using System.Security.Cryptography;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Infrastructure.Hashing;

/// <summary>
/// Read-only asynchronous SHA-256 hash provider optimized with 1 MB SequentialScan streaming
/// and pooled low-allocation partial hashing (head 4KB + tail 4KB).
/// </summary>
public sealed class Sha256FileHashProvider : IFileHashProvider
{
    private const int FullHashBufferSize = 1024 * 1024; // 1 MB sequential read buffer

    public async Task<PartialHashResult> ComputePartialSha256Async(
        string filePath,
        int sampleSizeBytes = 4096,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path must not be empty.", nameof(filePath));
        }

        if (sampleSizeBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleSizeBytes), "Sample size must be positive.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        int combinedSampleSize = checked(sampleSizeBytes * 2);

        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: Math.Max(sampleSizeBytes, 4096),
            options: FileOptions.Asynchronous);

        long length = stream.Length;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(combinedSampleSize);

        try
        {
            if (length <= combinedSampleSize)
            {
                int totalRead = await ReadUpToAsync(stream, buffer, 0, combinedSampleSize, cancellationToken)
                    .ConfigureAwait(false);
                return new PartialHashResult(ComputeSha256Hex(buffer.AsSpan(0, totalRead)), CoversEntireFile: true);
            }

            // Head sample (first sampleSizeBytes)
            int headRead = await ReadUpToAsync(stream, buffer, 0, sampleSizeBytes, cancellationToken)
                .ConfigureAwait(false);

            // Tail sample (last sampleSizeBytes)
            stream.Seek(-sampleSizeBytes, SeekOrigin.End);
            int tailRead = await ReadUpToAsync(stream, buffer, headRead, sampleSizeBytes, cancellationToken)
                .ConfigureAwait(false);

            return new PartialHashResult(
                ComputeSha256Hex(buffer.AsSpan(0, headRead + tailRead)),
                CoversEntireFile: false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public async Task<string> ComputeFullSha256Async(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path must not be empty.", nameof(filePath));
        }

        cancellationToken.ThrowIfCancellationRequested();

        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: FullHashBufferSize,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(FullHashBufferSize);

        try
        {
            int bytesRead;
            while ((bytesRead = await stream
                .ReadAsync(buffer.AsMemory(0, FullHashBufferSize), cancellationToken)
                .ConfigureAwait(false)) > 0)
            {
                hasher.AppendData(buffer, 0, bytesRead);
            }

            return GetIncrementalHashHex(hasher);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string ComputeSha256Hex(ReadOnlySpan<byte> data)
    {
        Span<byte> hashDestination = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(data, hashDestination);
        return Convert.ToHexString(hashDestination);
    }

    private static string GetIncrementalHashHex(IncrementalHash hasher)
    {
        Span<byte> hashDestination = stackalloc byte[SHA256.HashSizeInBytes];
        hasher.GetHashAndReset(hashDestination);
        return Convert.ToHexString(hashDestination);
    }

    private static async Task<int> ReadUpToAsync(
        Stream stream,
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        int totalRead = 0;
        while (totalRead < count)
        {
            int read = await stream
                .ReadAsync(buffer.AsMemory(offset + totalRead, count - totalRead), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
        }

        return totalRead;
    }
}
