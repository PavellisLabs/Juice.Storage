using Juice.Storage.Abstractions;
using Juice.Storage.S3;

namespace Microsoft.Extensions.DependencyInjection
{
    public static class S3StorageBuilderExtensions
    {
        /// <summary>
        /// Register <see cref="S3StorageProvider"/> for S3 endpoints (Amazon S3, MinIO and other S3 compatible services).
        /// </summary>
        public static IStorageBuilder AddS3Provider(this IStorageBuilder builder)
            => builder.AddStorageProvider<S3StorageProvider>();
    }
}
