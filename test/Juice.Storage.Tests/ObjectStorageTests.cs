using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Juice.Services;
using Juice.Storage.Abstractions;
using Xunit;

namespace Juice.Storage.Tests
{
    /// <summary>
    /// Shared tests for object storage providers (S3, Azure Blob) that write whole files only.
    /// </summary>
    public static class ObjectStorageTests
    {
        public static async Task File_should_write_read_and_delete_Async(IStorageProvider storage)
        {
            var file = "Test/" + StringIdGenerator.Instance.GenerateRandomId(26) + ".txt";
            var createdFile = await storage.CreateAsync(file, new CreateFileOptions { FileExistsBehavior = FileExistsBehavior.RaiseError }, default);

            Assert.Equal(file, createdFile);
            Assert.True(await storage.ExistsAsync(createdFile, default));
            Assert.Equal(0, await storage.FileSizeAsync(createdFile, default));

            using (var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("abcxyz123")))
            {
                await storage.WriteAsync(createdFile, stream, 0, new TransferOptions(), default);
            }
            Assert.Equal(9, await storage.FileSizeAsync(createdFile, default));

            using (var stream = await storage.ReadAsync(createdFile, default))
            using (var reader = new StreamReader(stream))
            {
                Assert.Equal("abcxyz123", await reader.ReadToEndAsync());
            }

            using (var stream = new MemoryStream(new byte[] { 1 }))
            {
                var ex = await Assert.ThrowsAsync<NotSupportedException>(()
                    => storage.WriteAsync(createdFile, stream, 9, new TransferOptions(), default));
                // guides the developer to direct uploads
                Assert.Contains("IStorageUrlSigner.GetUploadUrlAsync", ex.Message);
                Assert.Contains("offset 9 on " + createdFile, ex.Message);
            }

            await storage.PreserveModifiedTimeAsync(createdFile, DateTimeOffset.Now.AddDays(-1), default);
            Assert.Equal(9, await storage.FileSizeAsync(createdFile, default));

            await storage.DeleteAsync(createdFile, default);
            Assert.False(await storage.ExistsAsync(createdFile, default));
            // deleting a missing file is not an error
            await storage.DeleteAsync(createdFile, default);
        }

        public static async Task Large_non_seekable_stream_should_write_Async(IStorageProvider storage)
        {
            var file = "Test/" + StringIdGenerator.Instance.GenerateRandomId(26) + ".bin";
            var content = new byte[20 * 1024 * 1024 + 123];
            new Random(42).NextBytes(content);

            using (var stream = new NonSeekableStream(new MemoryStream(content)))
            {
                await storage.WriteAsync(file, stream, 0, new TransferOptions(), default);
            }

            Assert.Equal(content.Length, await storage.FileSizeAsync(file, default));
            using (var stream = await storage.ReadAsync(file, default))
            using (var copy = new MemoryStream())
            {
                await stream.CopyToAsync(copy);
                Assert.True(content.SequenceEqual(copy.ToArray()));
            }

            await storage.DeleteAsync(file, default);
        }

        public static async Task Signed_urls_should_upload_and_download_Async(IStorageProvider storage)
        {
            var signer = Assert.IsAssignableFrom<IStorageUrlSigner>(storage);
            var file = "Test/" + StringIdGenerator.Instance.GenerateRandomId(26) + ".txt";
            var uploadUrl = await signer.GetUploadUrlAsync(file, TimeSpan.FromMinutes(5), "text/plain", default);

            using var http = new HttpClient();
            using (var request = new HttpRequestMessage(HttpMethod.Put, uploadUrl))
            {
                request.Content = new StringContent("signed upload");
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
                // Azure requires the blob type on Put Blob, S3 ignores it
                request.Headers.Add("x-ms-blob-type", "BlockBlob");
                using var response = await http.SendAsync(request);
                Assert.True(response.IsSuccessStatusCode, $"Upload failed: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            }

            Assert.True(await storage.ExistsAsync(file, default));

            var downloadUrl = await signer.GetDownloadUrlAsync(file, TimeSpan.FromMinutes(5), default);
            Assert.Equal("signed upload", await http.GetStringAsync(downloadUrl));

            await storage.DeleteAsync(file, default);
        }

        private sealed class NonSeekableStream : Stream
        {
            private readonly Stream _inner;
            public NonSeekableStream(Stream inner) => _inner = inner;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _inner.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
