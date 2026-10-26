using System;
using System.Threading.Tasks;
using Azure.Storage;
using Azure.Storage.Blobs;
using Juice.Storage.Abstractions;
using Juice.XUnit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Juice.Storage.Tests
{
    /// <summary>
    /// Needs Azure Blob Storage or Azurite, for example:
    /// <c>docker run -d -p 10000:10000 mcr.microsoft.com/azure-storage/azurite azurite-blob --blobHost 0.0.0.0 --skipApiVersionCheck</c>.
    /// Override with JUICE_AZURE_URI, JUICE_AZURE_ACCOUNT and JUICE_AZURE_KEY.
    /// </summary>
    public class AzureBlobStorageTest
    {
        // Azurite well-known development account
        private static string Uri => Environment.GetEnvironmentVariable("JUICE_AZURE_URI") ?? "http://127.0.0.1:10000/devstoreaccount1/juice-test/xunit";
        private static string Account => Environment.GetEnvironmentVariable("JUICE_AZURE_ACCOUNT") ?? "devstoreaccount1";
        private static string Key => Environment.GetEnvironmentVariable("JUICE_AZURE_KEY")
            ?? "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";

        private static async Task<IStorageProvider> CreateStorageAsync()
        {
            var builder = new BlobUriBuilder(new Uri(Uri)) { BlobName = "" };
            var container = new BlobContainerClient(builder.ToUri(), new StorageSharedKeyCredential(Account, Key));
            await container.CreateIfNotExistsAsync();

            var services = new ServiceCollection().AddLogging();
            services.AddStorage(storage => storage.AddAzureBlobProvider());
            return services.BuildServiceProvider().GetRequiredService<IStorageProvider>()
                .Configure(new StorageEndpoint(Uri, default, Account, Key, Protocol.AzureBlob));
        }

        [IgnoreOnCIFact(DisplayName = "Azure: write, read, preserve modified time and delete")]
        public async Task File_should_write_read_and_delete_Async()
            => await ObjectStorageTests.File_should_write_read_and_delete_Async(await CreateStorageAsync());

        [IgnoreOnCIFact(DisplayName = "Azure: file exists and raise an error")]
        public async Task File_create_should_error_Async()
            => await SharedTests.File_create_should_error_Async(await CreateStorageAsync());

        [IgnoreOnCIFact(DisplayName = "Azure: file exists and add copy number")]
        public async Task File_create_should_add_copy_number_Async()
            => await SharedTests.File_create_should_add_copy_number_Async(await CreateStorageAsync());

        [IgnoreOnCIFact(DisplayName = "Azure: large non seekable stream")]
        public async Task Large_non_seekable_stream_should_write_Async()
            => await ObjectStorageTests.Large_non_seekable_stream_should_write_Async(await CreateStorageAsync());

        [IgnoreOnCIFact(DisplayName = "Azure: SAS urls upload and download")]
        public async Task Signed_urls_should_upload_and_download_Async()
            => await ObjectStorageTests.Signed_urls_should_upload_and_download_Async(await CreateStorageAsync());
    }
}
