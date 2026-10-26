using System.Text.RegularExpressions;
using System.Web;

namespace Juice.Storage.S3
{
    /// <summary>
    /// Bucket, key prefix and connection settings parsed from a <see cref="Abstractions.StorageEndpoint.Uri"/>.
    /// <para>Supported forms:</para>
    /// <list type="bullet">
    /// <item><c>https://s3.ap-southeast-1.amazonaws.com/bucket/prefix</c> (AWS, path style)</item>
    /// <item><c>https://bucket.s3.ap-southeast-1.amazonaws.com/prefix</c> (AWS, virtual hosted style)</item>
    /// <item><c>s3://bucket/prefix?region=ap-southeast-1</c> (AWS)</item>
    /// <item><c>http://minio.local:9000/bucket/prefix</c> (S3 compatible service, path style)</item>
    /// </list>
    /// <para>Query options: <c>region</c> (default <c>us-east-1</c>), <c>pathStyle</c> (default true for S3 compatible services).</para>
    /// </summary>
    public sealed class S3EndpointInfo
    {
        public const string DefaultRegion = "us-east-1";

        private static readonly Regex _awsVirtualHost = new(@"^(?<bucket>[a-z0-9][a-z0-9.\-]*)\.s3(?:[.\-](?<region>[a-z0-9\-]+))?\.amazonaws\.com$", RegexOptions.IgnoreCase);
        private static readonly Regex _awsPathStyleHost = new(@"^s3(?:[.\-](?<region>[a-z0-9\-]+))?\.amazonaws\.com$", RegexOptions.IgnoreCase);

        private S3EndpointInfo(string bucket, string prefix, string region, string? serviceUrl, bool forcePathStyle)
        {
            Bucket = bucket;
            Prefix = prefix;
            Region = region;
            ServiceUrl = serviceUrl;
            ForcePathStyle = forcePathStyle;
        }

        public string Bucket { get; }

        /// <summary>
        /// Key prefix inside the bucket, without leading or trailing '/', or empty.
        /// </summary>
        public string Prefix { get; }

        public string Region { get; }

        /// <summary>
        /// Service url of an S3 compatible service (scheme, host and port), or null for AWS.
        /// </summary>
        public string? ServiceUrl { get; }

        public bool ForcePathStyle { get; }

        public bool IsAws => ServiceUrl == null;

        public static S3EndpointInfo Parse(string uri)
        {
            if (string.IsNullOrWhiteSpace(uri))
            {
                throw new ArgumentException("StorageEndpoint uri must be configured.", nameof(uri));
            }
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
            {
                throw new ArgumentException($"S3 endpoint '{uri}' is not an absolute uri. Try https://s3.<region>.amazonaws.com/<bucket>, s3://<bucket> or http://<host>:<port>/<bucket>.", nameof(uri));
            }

            var query = HttpUtility.ParseQueryString(parsed.Query);
            var region = query["region"];
            bool? pathStyle = bool.TryParse(query["pathStyle"], out var ps) ? ps : null;
            var segments = parsed.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.UnescapeDataString)
                .ToList();

            if (parsed.Scheme.Equals("s3", StringComparison.OrdinalIgnoreCase))
            {
                return Create(uri, parsed.Host, segments, region ?? DefaultRegion, null, pathStyle ?? false);
            }

            if (!parsed.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"S3 endpoint '{uri}' must use s3, http or https scheme.", nameof(uri));
            }

            var virtualHost = _awsVirtualHost.Match(parsed.Host);
            if (virtualHost.Success)
            {
                return Create(uri, virtualHost.Groups["bucket"].Value, segments,
                    region ?? RegionOrDefault(virtualHost), null, pathStyle ?? false);
            }

            var pathStyleHost = _awsPathStyleHost.Match(parsed.Host);
            if (pathStyleHost.Success)
            {
                return Create(uri, segments.FirstOrDefault(), segments.Skip(1),
                    region ?? RegionOrDefault(pathStyleHost), null, pathStyle ?? true);
            }

            var serviceUrl = parsed.GetLeftPart(UriPartial.Authority);
            return Create(uri, segments.FirstOrDefault(), segments.Skip(1), region ?? DefaultRegion, serviceUrl, pathStyle ?? true);
        }

        private static string RegionOrDefault(Match match)
            => match.Groups["region"].Success ? match.Groups["region"].Value : DefaultRegion;

        private static S3EndpointInfo Create(string uri, string? bucket, IEnumerable<string> prefix, string region, string? serviceUrl, bool forcePathStyle)
        {
            if (string.IsNullOrWhiteSpace(bucket))
            {
                throw new ArgumentException($"S3 endpoint '{uri}' does not specify a bucket.", nameof(uri));
            }
            return new S3EndpointInfo(bucket!, string.Join("/", prefix), region, serviceUrl, forcePathStyle);
        }
    }
}
