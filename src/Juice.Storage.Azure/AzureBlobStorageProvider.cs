using System.Net;
using Azure;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Juice.Storage.Abstractions;
using Microsoft.Extensions.Logging;

namespace Juice.Storage.Azure
{
    /// <summary>
    /// Storage provider for Azure Blob Storage (and Azurite).
    /// <para>Endpoint uri: the container plus an optional blob name prefix, for example
    /// <c>https://account.blob.core.windows.net/container/prefix</c> or
    /// <c>http://127.0.0.1:10000/devstoreaccount1/container/prefix</c> (Azurite).
    /// A SAS query string on the uri is used as is.</para>
    /// <para>Credential: identity = account name (taken from the uri when empty), password = account key.
    /// Signed urls (<see cref="IStorageUrlSigner"/>) need the account key.</para>
    /// <para>Intended for direct client uploads: the host issues a SAS url with <see cref="GetUploadUrlAsync"/>
    /// and the client PUTs the file to Azure. Do not serve an Azure endpoint through the StorageMiddleware / IUploadManager
    /// section upload pipeline: <see cref="WriteAsync"/> only writes whole block blobs (offset 0) and logs
    /// <see cref="DirectUploadGuidance"/> before throwing for any other offset.</para>
    /// </summary>
    public class AzureBlobStorageProvider : StorageProviderBase, IStorageUrlSigner
    {
        /// <summary>
        /// Metadata key that keeps the original modified time, Azure does not allow setting Last-Modified.
        /// </summary>
        public const string ModifiedTimeMetadataKey = "juice_modified";

        private readonly ILogger _logger;
        private BlobContainerClient? _container;
        private string _prefix = "";

        public override Protocol[] Protocols => new Protocol[] { Protocol.AzureBlob };

        public AzureBlobStorageProvider(ILogger<AzureBlobStorageProvider> logger)
        {
            _logger = logger;
        }

        public override IStorageProvider Configure(StorageEndpoint endpoint, int? priority = default)
        {
            _container = null;
            return base.Configure(endpoint, priority);
        }

        public override IStorageProvider WithCredential(NetworkCredential credential)
        {
            _container = null;
            return base.WithCredential(credential);
        }

        public override async Task<string> CreateAsync(string filePath, CreateFileOptions options, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            if (await ExistsAsync(filePath, token))
            {
                var fileExistsBehavior = options?.FileExistsBehavior ?? FileExistsBehavior.RaiseError;
                switch (fileExistsBehavior)
                {
                    case FileExistsBehavior.Replace:
                        break;
                    case FileExistsBehavior.AscendedCopyNumber:
                        filePath = await GetNameAscendedCopyNumberAsync(filePath, default, token);
                        break;
                    default: throw new IOException("File is already exists.");
                }
            }
            using var empty = new MemoryStream();
            await GetBlob(filePath).UploadAsync(empty, overwrite: true, token);
            return filePath;
        }

        public override async Task WriteAsync(string filePath, Stream stream, long offset, TransferOptions options, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            if (offset != 0)
            {
                _logger.LogWarning(DirectUploadGuidance.SectionWriteTemplate, "Azure Blob Storage", offset, filePath);
                throw new NotSupportedException(DirectUploadGuidance.SectionWrite("Azure Blob Storage", offset, filePath));
            }
            await GetBlob(filePath).UploadAsync(stream, new BlobUploadOptions
            {
                TransferOptions = new StorageTransferOptions
                {
                    InitialTransferSize = options?.BufferSize,
                    MaximumTransferSize = options?.BufferSize
                }
            }, token);
        }

        public override async Task<Stream> ReadAsync(string filePath, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            return await GetBlob(filePath).OpenReadAsync(new BlobOpenReadOptions(allowModifications: false), token);
        }

        public override async Task<bool> ExistsAsync(string filePath, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            return await GetBlob(filePath).ExistsAsync(token);
        }

        public override async Task<long> FileSizeAsync(string filePath, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            var properties = await GetBlob(filePath).GetPropertiesAsync(cancellationToken: token);
            return properties.Value.ContentLength;
        }

        public override async Task DeleteAsync(string filePath, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            await GetBlob(filePath).DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: token);
        }

        /// <summary>
        /// Keep <paramref name="modifiedTime"/> in the blob metadata <see cref="ModifiedTimeMetadataKey"/>.
        /// </summary>
        public override async Task PreserveModifiedTimeAsync(string filePath, DateTimeOffset? modifiedTime, CancellationToken token)
        {
            if (!modifiedTime.HasValue)
            {
                return;
            }
            filePath = NormalizePath(filePath);
            var blob = GetBlob(filePath);
            var properties = await blob.GetPropertiesAsync(cancellationToken: token);
            var metadata = new Dictionary<string, string>(properties.Value.Metadata, StringComparer.OrdinalIgnoreCase)
            {
                [ModifiedTimeMetadataKey] = modifiedTime.Value.ToString("o")
            };
            await blob.SetMetadataAsync(metadata, new BlobRequestConditions { IfMatch = properties.Value.ETag }, token);
        }

        public Task<Uri> GetDownloadUrlAsync(string filePath, TimeSpan expiry, CancellationToken token)
            => Task.FromResult(GetSasUri(filePath, BlobSasPermissions.Read, expiry, default));

        public Task<Uri> GetUploadUrlAsync(string filePath, TimeSpan expiry, string? contentType, CancellationToken token)
            => Task.FromResult(GetSasUri(filePath, BlobSasPermissions.Create | BlobSasPermissions.Write, expiry, contentType));

        private Uri GetSasUri(string filePath, BlobSasPermissions permissions, TimeSpan expiry, string? contentType)
        {
            filePath = NormalizePath(filePath);
            var blob = GetBlob(filePath);
            if (!blob.CanGenerateSasUri)
            {
                throw new NotSupportedException("Signed urls need the storage account key as the endpoint credential.");
            }
            var builder = new BlobSasBuilder(permissions, DateTimeOffset.UtcNow.Add(expiry))
            {
                BlobContainerName = blob.BlobContainerName,
                BlobName = blob.Name,
                Resource = "b"
            };
            if (!string.IsNullOrEmpty(contentType))
            {
                builder.ContentType = contentType;
            }
            return blob.GenerateSasUri(builder);
        }

        protected override async Task<IList<string>> FindFileVersionsAsync(string filePath, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            var container = GetContainer();
            var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(filePath);
            var extension = Path.GetExtension(filePath);
            var directory = GetDirectoryPart(filePath);
            var searchPrefix = GetBlobName(string.IsNullOrEmpty(directory) ? fileNameWithoutExtension : directory + "/" + fileNameWithoutExtension);
            var prefixLength = string.IsNullOrEmpty(_prefix) ? 0 : _prefix.Length + 1;

            var files = new List<string>();
            await foreach (var item in container.GetBlobsAsync(new GetBlobsOptions { Prefix = searchPrefix }, token))
            {
                var relative = item.Name.Substring(prefixLength);
                if (GetDirectoryPart(relative) == directory
                    && Path.GetExtension(relative).Equals(extension, StringComparison.OrdinalIgnoreCase))
                {
                    files.Add(relative);
                }
            }
            return files;
        }

        private BlobClient GetBlob(string normalizedPath)
            => GetContainer().GetBlobClient(GetBlobName(normalizedPath));

        private string GetBlobName(string normalizedPath)
        {
            GetContainer();
            return string.IsNullOrEmpty(_prefix) ? normalizedPath : _prefix + "/" + normalizedPath;
        }

        private BlobContainerClient GetContainer()
        {
            if (_container != null)
            {
                return _container;
            }
            CheckEndpoint();
            var builder = new BlobUriBuilder(new Uri(StorageEndpoint!.Uri));
            if (string.IsNullOrEmpty(builder.BlobContainerName))
            {
                throw new ArgumentException($"Azure endpoint '{StorageEndpoint.Uri}' does not specify a container.");
            }
            _prefix = (builder.BlobName ?? "").Trim('/');
            builder.BlobName = "";

            if (!string.IsNullOrEmpty(Credential?.Password))
            {
                builder.Sas = null;
                var accountName = string.IsNullOrEmpty(Credential!.UserName) ? builder.AccountName : Credential.UserName;
                _container = new BlobContainerClient(builder.ToUri(), new StorageSharedKeyCredential(accountName, Credential.Password));
            }
            else
            {
                _container = new BlobContainerClient(builder.ToUri());
            }
            return _container;
        }
    }
}
