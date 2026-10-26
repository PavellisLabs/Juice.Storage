using System;
using System.Threading.Tasks;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Util;
using Juice.Storage.Abstractions;
using Juice.Storage.S3;
using Protocol = Juice.Storage.Abstractions.Protocol;
using Juice.XUnit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Juice.Storage.Tests
{
    /// <summary>
    /// Needs an S3 compatible service, for example:
    /// <c>docker run -d -p 9000:9000 minio/minio server /data</c>.
    /// Override with JUICE_S3_URI, JUICE_S3_ACCESS_KEY and JUICE_S3_SECRET_KEY.
    /// </summary>
    public class S3StorageTest
    {
        private static string Uri => Environment.GetEnvironmentVariable("JUICE_S3_URI") ?? "http://127.0.0.1:9000/juice-test/xunit";
        private static string AccessKey => Environment.GetEnvironmentVariable("JUICE_S3_ACCESS_KEY") ?? "minioadmin";
        private static string SecretKey => Environment.GetEnvironmentVariable("JUICE_S3_SECRET_KEY") ?? "minioadmin";

        private static async Task<IStorageProvider> CreateStorageAsync()
        {
            var info = S3EndpointInfo.Parse(Uri);
            if (!info.IsAws)
            {
                using var client = new AmazonS3Client(new BasicAWSCredentials(AccessKey, SecretKey),
                    new AmazonS3Config { ServiceURL = info.ServiceUrl, ForcePathStyle = true, AuthenticationRegion = info.Region });
                if (!await AmazonS3Util.DoesS3BucketExistV2Async(client, info.Bucket))
                {
                    await client.PutBucketAsync(info.Bucket);
                }
            }

            var services = new ServiceCollection().AddLogging();
            services.AddStorage(storage => storage.AddS3Provider());
            return services.BuildServiceProvider().GetRequiredService<IStorageProvider>()
                .Configure(new StorageEndpoint(Uri, default, AccessKey, SecretKey, Protocol.S3));
        }

        [IgnoreOnCIFact(DisplayName = "S3: write, read, preserve modified time and delete")]
        public async Task File_should_write_read_and_delete_Async()
            => await ObjectStorageTests.File_should_write_read_and_delete_Async(await CreateStorageAsync());

        [IgnoreOnCIFact(DisplayName = "S3: file exists and raise an error")]
        public async Task File_create_should_error_Async()
            => await SharedTests.File_create_should_error_Async(await CreateStorageAsync());

        [IgnoreOnCIFact(DisplayName = "S3: file exists and add copy number")]
        public async Task File_create_should_add_copy_number_Async()
            => await SharedTests.File_create_should_add_copy_number_Async(await CreateStorageAsync());

        [IgnoreOnCIFact(DisplayName = "S3: large non seekable stream uses multipart upload")]
        public async Task Large_non_seekable_stream_should_write_Async()
            => await ObjectStorageTests.Large_non_seekable_stream_should_write_Async(await CreateStorageAsync());

        [IgnoreOnCIFact(DisplayName = "S3: presigned urls upload and download")]
        public async Task Signed_urls_should_upload_and_download_Async()
            => await ObjectStorageTests.Signed_urls_should_upload_and_download_Async(await CreateStorageAsync());
    }
}
