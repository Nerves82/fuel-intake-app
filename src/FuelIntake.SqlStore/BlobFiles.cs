using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace FuelIntake.SqlStore;

/// <summary>Where case files' bytes are kept. Names are "{CaseId}/{DocumentId}"; never client names.</summary>
public interface IBlobFiles
{
    Task UploadAsync(string blobName, byte[] content, string contentType, CancellationToken ct = default);
    Task<byte[]> DownloadAsync(string blobName, CancellationToken ct = default);
}

/// <summary>
/// One private Azure Blob Storage container. PROD signs in with the staff member's Microsoft account (no keys);
/// DEV may use a connection string (Azurite on a dev machine, or a DEV account).
/// </summary>
public sealed class AzureBlobFiles(BlobContainerClient container) : IBlobFiles
{
    public static AzureBlobFiles FromUrl(Uri containerUrl, TokenCredential credential) => new(new BlobContainerClient(containerUrl, credential));

    public static AzureBlobFiles FromConnectionString(string connectionString, string containerName) =>
        new(new BlobContainerClient(connectionString, containerName));

    /// <summary>Creates the container if it's missing (DEV only: PROD's is made in the Azure portal).</summary>
    public async Task EnsureContainerAsync(CancellationToken ct = default) =>
        await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);

    public async Task UploadAsync(string blobName, byte[] content, string contentType, CancellationToken ct = default) =>
        await container.GetBlobClient(blobName).UploadAsync(new BinaryData(content),
            new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = contentType } }, ct);

    public async Task<byte[]> DownloadAsync(string blobName, CancellationToken ct = default) =>
        (await container.GetBlobClient(blobName).DownloadContentAsync(ct)).Value.Content.ToArray();
}

/// <summary>Blob storage in memory, for tests and the browser preview.</summary>
public sealed class MemoryBlobFiles : IBlobFiles
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> blobs = new();

    public IReadOnlyCollection<string> Names => blobs.Keys.ToList();

    public Task UploadAsync(string blobName, byte[] content, string contentType, CancellationToken ct = default)
    {
        blobs[blobName] = content.ToArray();
        return Task.CompletedTask;
    }

    public Task<byte[]> DownloadAsync(string blobName, CancellationToken ct = default) =>
        blobs.TryGetValue(blobName, out var b) ? Task.FromResult(b.ToArray()) : throw new FileNotFoundException("No such file in storage.");
}

/// <summary>
/// DEV only: test clients' files in a folder on this computer (DEV has no Azure storage). Blob names are
/// "{CaseId}/{DocumentId}", so no client names end up in the folder either.
/// </summary>
public sealed class FolderBlobFiles(string root) : IBlobFiles
{
    public string Root { get; } = Path.GetFullPath(root);

    private string PathOf(string blobName)
    {
        var parts = blobName.Split('/');
        if (parts.Length == 0 || parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("Not a file name this store keeps: " + blobName, nameof(blobName));
        return Path.Combine([Root, .. parts]);
    }

    public async Task UploadAsync(string blobName, byte[] content, string contentType, CancellationToken ct = default)
    {
        var path = PathOf(blobName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content, ct);
    }

    public Task<byte[]> DownloadAsync(string blobName, CancellationToken ct = default) =>
        File.ReadAllBytesAsync(PathOf(blobName), ct);
}
