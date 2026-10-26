using System;
using Juice.Storage.S3;
using Xunit;

namespace Juice.Storage.Tests
{
    public class S3EndpointInfoTest
    {
        [Theory(DisplayName = "Parse AWS endpoints")]
        [InlineData("https://s3.ap-southeast-1.amazonaws.com/bucket/dir/sub", "bucket", "dir/sub", "ap-southeast-1", true)]
        [InlineData("https://bucket.s3.ap-southeast-1.amazonaws.com/dir", "bucket", "dir", "ap-southeast-1", false)]
        [InlineData("https://my.bucket.s3.amazonaws.com", "my.bucket", "", "us-east-1", false)]
        [InlineData("s3://bucket/dir?region=eu-west-1", "bucket", "dir", "eu-west-1", false)]
        public void Parse_aws(string uri, string bucket, string prefix, string region, bool pathStyle)
        {
            var info = S3EndpointInfo.Parse(uri);

            Assert.True(info.IsAws);
            Assert.Null(info.ServiceUrl);
            Assert.Equal(bucket, info.Bucket);
            Assert.Equal(prefix, info.Prefix);
            Assert.Equal(region, info.Region);
            Assert.Equal(pathStyle, info.ForcePathStyle);
        }

        [Theory(DisplayName = "Parse S3 compatible endpoints")]
        [InlineData("http://minio.local:9000/bucket", "http://minio.local:9000", "bucket", "", "us-east-1", true)]
        [InlineData("https://s3.hn-1.cloud.example.vn/nearline/eam/files?region=hn-1", "https://s3.hn-1.cloud.example.vn", "nearline", "eam/files", "hn-1", true)]
        [InlineData("http://127.0.0.1:9000/bucket/a%20b?pathStyle=false", "http://127.0.0.1:9000", "bucket", "a b", "us-east-1", false)]
        public void Parse_compatible(string uri, string serviceUrl, string bucket, string prefix, string region, bool pathStyle)
        {
            var info = S3EndpointInfo.Parse(uri);

            Assert.False(info.IsAws);
            Assert.Equal(serviceUrl, info.ServiceUrl);
            Assert.Equal(bucket, info.Bucket);
            Assert.Equal(prefix, info.Prefix);
            Assert.Equal(region, info.Region);
            Assert.Equal(pathStyle, info.ForcePathStyle);
        }

        [Theory(DisplayName = "Reject endpoints without bucket or with unsupported scheme")]
        [InlineData("http://minio.local:9000")]
        [InlineData("https://s3.amazonaws.com/")]
        [InlineData("ftp://host/bucket")]
        [InlineData("bucket/dir")]
        [InlineData("")]
        public void Parse_invalid(string uri)
        {
            Assert.Throws<ArgumentException>(() => S3EndpointInfo.Parse(uri));
        }
    }
}
