namespace Juice.Storage.Abstractions
{
    /// <summary>
    /// Guidance for object storage providers (S3, Azure Blob...) that are meant to be uploaded to directly by clients
    /// with an <see cref="IStorageUrlSigner"/> url instead of through the section upload pipeline.
    /// </summary>
    public static class DirectUploadGuidance
    {
        /// <summary>
        /// Log message template used when a caller writes a file in sections (offset &gt; 0),
        /// e.g. the default upload manager behind the StorageMiddleware.
        /// </summary>
        public const string SectionWriteTemplate =
            "{Storage} can not append to a file (offset {Offset} on {FilePath}). Clients must upload directly to the storage: "
            + "issue an upload url with IStorageUrlSigner.GetUploadUrlAsync (authorize, check quota and name the file before issuing it), "
            + "then record the file when the client reports completion. "
            + "Do not serve this endpoint through the StorageMiddleware / IUploadManager section upload pipeline; "
            + "server side writes are limited to whole files from offset 0.";

        /// <summary>
        /// <see cref="SectionWriteTemplate"/> with its values, for exception messages.
        /// </summary>
        public static string SectionWrite(string storage, long offset, string filePath)
            => SectionWriteTemplate
                .Replace("{Storage}", storage)
                .Replace("{Offset}", offset.ToString())
                .Replace("{FilePath}", filePath);
    }
}
