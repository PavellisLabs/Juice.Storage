namespace Juice.Storage.Abstractions
{
    public enum Protocol
    {
        Smb = 0,
        VirtualDirectory = 1,
        LocalDisk = 2,
        Ftp = 3,
        /// <summary>
        /// Amazon S3 and S3 compatible object storage (MinIO, Ceph...)
        /// </summary>
        S3 = 4,
        /// <summary>
        /// Azure Blob Storage (and Azurite)
        /// </summary>
        AzureBlob = 5,
        NotSupported = 9999
    }
}
