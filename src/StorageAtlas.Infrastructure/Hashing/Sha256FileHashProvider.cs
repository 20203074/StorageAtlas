using System.Buffers;
using System.Security.Cryptography;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Infrastructure.Hashing;

/// <summary>
/// Read-only asynchronous SHA-256 hash provider supporting progressive partial and full file hashing.
/// </summary>
public sealed class Sha256FileHashProvider : IFileHashProvider
{
    private const int FullHashBufferSize = 81_920;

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

        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: Math.Max(sampleSizeBytes, 4096),
            useAsync: true);

        long length = stream.Length;
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        if (length <= sampleSizeBytes * 2L)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(sampleSizeBytes * 2, 4096));
            try
            {
                int bytesRead;
                while ((bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hasher.AppendData(buffer, 0, bytesRead);
                }

                byte[] fullHash = hasher.GetHashAndReset();
                return new PartialHashResult(Convert.ToHexString(fullHash), CoversEntireFile: true);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        byte[] sampleBuffer = ArrayPool<byte>.Shared.Rent(sampleSizeBytes);
        try
        {
            // Head sample (first sampleSizeBytes)
            int headRead = await ReadUpToAsync(stream, sampleBuffer, sampleSizeBytes, cancellationToken).ConfigureAwait(false);
            if (headRead > 0)
            {
                hasher.AppendData(sampleBuffer, 0, headRead);
            }

            // Tail sample (last sampleSizeBytes)
            stream.Seek(-sampleSizeBytes, SeekOrigin.End);
            int tailRead = await ReadUpToAsync(stream, sampleBuffer, sampleSizeBytes, cancellationToken).ConfigureAwait(false);
            if (tailRead > 0)
            {
                hasher.AppendData(sampleBuffer, 0, tailRead);
            }

            byte[] partialHash = hasher.GetHashAndReset();
            return new PartialHashResult(Convert.ToHexString(partialHash), CoversEntireFile: false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(sampleBuffer);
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
            useAsync: true);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(FullHashBufferSize);

        try
        {
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer.AsMemory(0, FullHashBufferSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                hasher.AppendData(buffer, 0, bytesRead);
            }

            byte[] hash = hasher.GetHashAndReset();
            return Convert.ToHexString(hash);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<int> ReadUpToAsync(
        Stream stream,
        byte[] buffer,
        int count,
        CancellationToken cancellationToken)
    {
        int totalRead = 0;
        while (totalRead < count)
        {
            int read = await stream
                .ReadAsync(buffer.AsMemory(totalRead, count - totalRead), cancellationToken)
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
