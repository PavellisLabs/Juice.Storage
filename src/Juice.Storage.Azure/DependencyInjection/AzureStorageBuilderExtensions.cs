using Juice.Storage.Abstractions;
using Juice.Storage.Azure;

namespace Microsoft.Extensions.DependencyInjection
{
    public static class AzureStorageBuilderExtensions
    {
        /// <summary>
        /// Register <see cref="AzureBlobStorageProvider"/> for Azure Blob Storage endpoints.
        /// </summary>
        public static IStorageBuilder AddAzureBlobProvider(this IStorageBuilder builder)
            => builder.AddStorageProvider<AzureBlobStorageProvider>();
    }
}
