namespace Juice.Storage.Abstractions
{
    /// <summary>
    /// Optional capability of a storage provider that lets clients transfer files directly with the storage
    /// (S3 presigned url, Azure SAS url...) instead of streaming through the web host.
    /// </summary>
    public interface IStorageUrlSigner
    {
        /// <summary>
        /// Time-limited url to read the file with an HTTP GET.
        /// </summary>
        Task<Uri> GetDownloadUrlAsync(string filePath, TimeSpan expiry, CancellationToken token);

        /// <summary>
        /// Time-limited url to write the whole file with a single HTTP PUT.
        /// <para>S3 signs <paramref name="contentType"/>: the client must send the same Content-Type header.
        /// Azure does not constrain the upload with it; the client sets the blob type and content type headers itself.</para>
        /// <para>Authorize the caller, check quota and generate the file name before issuing the url, and record the file
        /// when the client reports completion: a direct upload bypasses <c>IUploadManager</c>. See <see cref="DirectUploadGuidance"/>.</para>
        /// </summary>
        Task<Uri> GetUploadUrlAsync(string filePath, TimeSpan expiry, string? contentType, CancellationToken token);
    }
}
