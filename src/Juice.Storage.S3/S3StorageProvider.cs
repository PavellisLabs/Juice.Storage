using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Juice.Storage.Abstractions;
using Microsoft.Extensions.Logging;
using Protocol = Juice.Storage.Abstractions.Protocol;

namespace Juice.Storage.S3
{
    /// <summary>
    /// Storage provider for Amazon S3 and S3 compatible object storage (MinIO, Ceph...).
    /// <para>Endpoint uri: see <see cref="S3EndpointInfo"/>. Credential: identity = access key id,
    /// password = secret access key; without a credential the AWS SDK default credential chain is used.</para>
    /// <para>Intended for direct client uploads: the host issues a presigned url with <see cref="GetUploadUrlAsync"/>
    /// and the client PUTs the file to S3. Do not serve an S3 endpoint through the StorageMiddleware / IUploadManager
    /// section upload pipeline: S3 objects can not be appended, so <see cref="WriteAsync"/> only writes whole files
    /// (offset 0) and logs <see cref="DirectUploadGuidance"/> before throwing for any other offset.</para>
    /// </summary>
    public class S3StorageProvider : StorageProviderBase, IStorageUrlSigner
    {
        /// <summary>
        /// Metadata key that keeps the original modified time, S3 does not allow setting Last-Modified.
        /// </summary>
        public const string ModifiedTimeMetadataKey = "juice-modified";

        private const long PartSize = 8 * 1024 * 1024;
        private const long MaxSingleCopySize = 5L * 1024 * 1024 * 1024;

        private readonly ILogger _logger;
        private AmazonS3Client? _client;
        private S3EndpointInfo? _info;

        public override Protocol[] Protocols => new Protocol[] { Protocol.S3 };

        public S3StorageProvider(ILogger<S3StorageProvider> logger)
        {
            _logger = logger;
        }

        public override IStorageProvider Configure(StorageEndpoint endpoint, int? priority = default)
        {
            ResetClient();
            return base.Configure(endpoint, priority);
        }

        public override IStorageProvider WithCredential(NetworkCredential credential)
        {
            ResetClient();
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
            await PutObjectAsync(filePath, empty, token);
            return filePath;
        }

        public override async Task WriteAsync(string filePath, Stream stream, long offset, TransferOptions options, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            if (offset != 0)
            {
                _logger.LogWarning(DirectUploadGuidance.SectionWriteTemplate, "S3", offset, filePath);
                throw new NotSupportedException(DirectUploadGuidance.SectionWrite("S3", offset, filePath));
            }

            var (client, info) = GetClient();
            var key = GetKey(filePath);
            var buffer = new byte[PartSize];
            var length = await FillAsync(stream, buffer, token);
            if (length < PartSize)
            {
                using var single = new MemoryStream(buffer, 0, length);
                await PutObjectAsync(filePath, single, token);
                return;
            }

            // Large stream: multipart upload with bounded memory, the stream does not need to be seekable
            var upload = await client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest
            {
                BucketName = info.Bucket,
                Key = key
            }, token);
            try
            {
                var parts = new List<PartETag>();
                var partNumber = 1;
                while (length > 0)
                {
                    using var part = new MemoryStream(buffer, 0, length);
                    var response = await client.UploadPartAsync(new UploadPartRequest
                    {
                        BucketName = info.Bucket,
                        Key = key,
                        UploadId = upload.UploadId,
                        PartNumber = partNumber,
                        InputStream = part,
                        PartSize = length,
                        UseChunkEncoding = info.IsAws
                    }, token);
                    parts.Add(new PartETag(partNumber++, response.ETag));
                    length = length < PartSize ? 0 : await FillAsync(stream, buffer, token);
                }
                await client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
                {
                    BucketName = info.Bucket,
                    Key = key,
                    UploadId = upload.UploadId,
                    PartETags = parts
                }, token);
            }
            catch
            {
                await client.AbortMultipartUploadAsync(info.Bucket, key, upload.UploadId, CancellationToken.None);
                throw;
            }
        }

        public override async Task<Stream> ReadAsync(string filePath, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            var (client, info) = GetClient();
            var response = await client.GetObjectAsync(info.Bucket, GetKey(filePath), token);
            return response.ResponseStream;
        }

        public override async Task<bool> ExistsAsync(string filePath, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            var (client, info) = GetClient();
            try
            {
                await client.GetObjectMetadataAsync(info.Bucket, GetKey(filePath), token);
                return true;
            }
            catch (AmazonS3Exception ex) when (IsNotFound(ex))
            {
                return false;
            }
        }

        public override async Task<long> FileSizeAsync(string filePath, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            var (client, info) = GetClient();
            var metadata = await client.GetObjectMetadataAsync(info.Bucket, GetKey(filePath), token);
            return metadata.ContentLength;
        }

        public override async Task DeleteAsync(string filePath, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            var (client, info) = GetClient();
            await client.DeleteObjectAsync(info.Bucket, GetKey(filePath), token);
        }

        /// <summary>
        /// Keep <paramref name="modifiedTime"/> in the object metadata <see cref="ModifiedTimeMetadataKey"/>
        /// by copying the object onto itself.
        /// </summary>
        /// <exception cref="NotSupportedException">The object is larger than 5 GB and can not be copied in one request.</exception>
        public override async Task PreserveModifiedTimeAsync(string filePath, DateTimeOffset? modifiedTime, CancellationToken token)
        {
            if (!modifiedTime.HasValue)
            {
                return;
            }
            filePath = NormalizePath(filePath);
            var (client, info) = GetClient();
            var key = GetKey(filePath);
            var metadata = await client.GetObjectMetadataAsync(info.Bucket, key, token);
            if (metadata.ContentLength > MaxSingleCopySize)
            {
                throw new NotSupportedException("Modified time can not be preserved on S3 objects larger than 5 GB.");
            }
            var request = new CopyObjectRequest
            {
                SourceBucket = info.Bucket,
                SourceKey = key,
                DestinationBucket = info.Bucket,
                DestinationKey = key,
                MetadataDirective = S3MetadataDirective.REPLACE,
                ContentType = metadata.Headers.ContentType
            };
            foreach (var metadataKey in metadata.Metadata.Keys)
            {
                request.Metadata.Add(metadataKey, metadata.Metadata[metadataKey]);
            }
            request.Metadata.Add(ModifiedTimeMetadataKey, modifiedTime.Value.ToString("o"));
            await client.CopyObjectAsync(request, token);
        }

        public Task<Uri> GetDownloadUrlAsync(string filePath, TimeSpan expiry, CancellationToken token)
            => GetPresignedUrlAsync(filePath, HttpVerb.GET, expiry, default);

        public Task<Uri> GetUploadUrlAsync(string filePath, TimeSpan expiry, string? contentType, CancellationToken token)
            => GetPresignedUrlAsync(filePath, HttpVerb.PUT, expiry, contentType);

        private async Task<Uri> GetPresignedUrlAsync(string filePath, HttpVerb verb, TimeSpan expiry, string? contentType)
        {
            filePath = NormalizePath(filePath);
            var (client, info) = GetClient();
            var request = new GetPreSignedUrlRequest
            {
                BucketName = info.Bucket,
                Key = GetKey(filePath),
                Verb = verb,
                Expires = DateTime.UtcNow.Add(expiry),
                Protocol = info.ServiceUrl?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true
                    ? Amazon.S3.Protocol.HTTP : Amazon.S3.Protocol.HTTPS
            };
            if (!string.IsNullOrEmpty(contentType))
            {
                request.ContentType = contentType;
            }
            return new Uri(await client.GetPreSignedURLAsync(request));
        }

        protected override async Task<IList<string>> FindFileVersionsAsync(string filePath, CancellationToken token)
        {
            filePath = NormalizePath(filePath);
            var (client, info) = GetClient();
            var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(filePath);
            var extension = Path.GetExtension(filePath);
            var directory = GetDirectoryPart(filePath);
            var searchPrefix = GetKey(string.IsNullOrEmpty(directory) ? fileNameWithoutExtension : directory + "/" + fileNameWithoutExtension);
            var keyPrefixLength = string.IsNullOrEmpty(info.Prefix) ? 0 : info.Prefix.Length + 1;

            var files = new List<string>();
            string? continuationToken = null;
            do
            {
                var response = await client.ListObjectsV2Async(new ListObjectsV2Request
                {
                    BucketName = info.Bucket,
                    Prefix = searchPrefix,
                    ContinuationToken = continuationToken
                }, token);
                foreach (var entry in response.S3Objects ?? new List<S3Object>())
                {
                    var relative = entry.Key.Substring(keyPrefixLength);
                    if (GetDirectoryPart(relative) == directory
                        && Path.GetExtension(relative).Equals(extension, StringComparison.OrdinalIgnoreCase))
                    {
                        files.Add(relative);
                    }
                }
                continuationToken = response.IsTruncated == true ? response.NextContinuationToken : null;
            }
            while (continuationToken != null);
            return files;
        }

        private async Task PutObjectAsync(string normalizedPath, Stream content, CancellationToken token)
        {
            var (client, info) = GetClient();
            await client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = info.Bucket,
                Key = GetKey(normalizedPath),
                InputStream = content,
                AutoCloseStream = false,
                UseChunkEncoding = info.IsAws
            }, token);
        }

        private string GetKey(string normalizedPath)
        {
            var (_, info) = GetClient();
            return string.IsNullOrEmpty(info.Prefix) ? normalizedPath : info.Prefix + "/" + normalizedPath;
        }

        private (AmazonS3Client Client, S3EndpointInfo Info) GetClient()
        {
            if (_client != null && _info != null)
            {
                return (_client, _info);
            }
            CheckEndpoint();
            var info = S3EndpointInfo.Parse(StorageEndpoint!.Uri);
            var config = new AmazonS3Config { ForcePathStyle = info.ForcePathStyle };
            if (info.IsAws)
            {
                config.RegionEndpoint = RegionEndpoint.GetBySystemName(info.Region);
            }
            else
            {
                config.ServiceURL = info.ServiceUrl;
                config.AuthenticationRegion = info.Region;
                // S3 compatible services do not all accept the flexible checksums the SDK sends by default
                config.RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED;
                config.ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED;
            }
            _client = !string.IsNullOrEmpty(Credential?.UserName)
                ? new AmazonS3Client(new BasicAWSCredentials(Credential!.UserName, Credential.Password), config)
                : new AmazonS3Client(config);
            _info = info;
            return (_client, _info);
        }

        private void ResetClient()
        {
            _client?.Dispose();
            _client = null;
            _info = null;
        }

        private static async Task<int> FillAsync(Stream stream, byte[] buffer, CancellationToken token)
        {
            var length = 0;
            int read;
            while (length < buffer.Length && (read = await stream.ReadAsync(buffer, length, buffer.Length - length, token)) > 0)
            {
                length += read;
            }
            return length;
        }

        private static bool IsNotFound(AmazonS3Exception ex)
            => ex.StatusCode == HttpStatusCode.NotFound
                || string.Equals(ex.ErrorCode, "NoSuchKey", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ex.ErrorCode, "NotFound", StringComparison.OrdinalIgnoreCase);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ResetClient();
            }
            base.Dispose(disposing);
        }
    }
}
