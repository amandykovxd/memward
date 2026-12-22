#nullable enable
using System;

namespace MemWard.Reporting
{
    /// <summary>The receiver's base URL, with the checks every transport makes on it, on the token and on request paths.</summary>
    internal sealed class AnticheatEndpoint
    {
        /// <summary>The largest response body a transport accepts, in bytes.</summary>
        internal const int MaxResponseBytes = 1024 * 1024;

        private readonly string _baseUrl;

        internal AnticheatEndpoint(Uri endpoint, string bearerToken, bool allowInsecureHttp)
        {
            if (endpoint is null)
            {
                throw new ArgumentNullException(nameof(endpoint));
            }

            if (bearerToken is null)
            {
                throw new ArgumentNullException(nameof(bearerToken));
            }

            if (!endpoint.IsAbsoluteUri
                || !(endpoint.Scheme == Uri.UriSchemeHttps || (allowInsecureHttp && endpoint.Scheme == Uri.UriSchemeHttp)))
            {
                throw new ArgumentException(
                    allowInsecureHttp ? "The endpoint must be an http or https URL." : "The endpoint must be an https URL.",
                    nameof(endpoint));
            }

            if (endpoint.UserInfo.Length > 0 || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0)
            {
                throw new ArgumentException("The endpoint must not contain user information, a query or a fragment.", nameof(endpoint));
            }

            if (bearerToken.Length < 32)
            {
                throw new ArgumentException("The bearer token must contain at least 32 characters.", nameof(bearerToken));
            }

            foreach (char c in bearerToken)
            {
                if (c <= ' ' || c > '~')
                {
                    throw new ArgumentException("The bearer token must contain only visible ASCII characters.", nameof(bearerToken));
                }
            }

            _baseUrl = endpoint.AbsoluteUri.TrimEnd('/');
        }

        /// <summary>The URL for one <see cref="IAnticheatTransport.SendAsync"/> call: the path appended to the endpoint's own.</summary>
        internal Uri RequestUri(string method, string path)
        {
            if (method is null)
            {
                throw new ArgumentNullException(nameof(method));
            }

            if (path is null || path.Length == 0 || path[0] != '/')
            {
                throw new ArgumentException("The path must start with '/'.", nameof(path));
            }

            return new Uri(_baseUrl + path);
        }
    }
}
