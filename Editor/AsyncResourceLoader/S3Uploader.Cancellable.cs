using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Com.Scheherazade.Common.AsyncResourceLoader.Editor
{
    public static partial class S3Uploader
    {
        /// <summary>Allowlisted single-object upload with bounded lifetime. Never lists or deletes remote objects.</summary>
        public static async Task<S3Result> PutObjectCancellableAsync(S3UploadSettings settings, string key, byte[] data,
            string contentType, int timeoutSeconds, CancellationToken cancellationToken)
        {
            if (settings == null || !settings.IsValid || data == null) throw new ArgumentException("Invalid S3 publication configuration.");
            string payloadHash = Sha256Hex(data);
            string date = DateTime.UtcNow.ToString(Iso8601Format);
            string url = BuildUrl(settings, key);
            string host = BuildHost(settings);
            var headers = new Dictionary<string, string> { { "host", host }, { "x-amz-content-sha256", payloadHash }, { "x-amz-date", date } };
            AppendContentHeaders(headers, contentType, settings.PublicRead);
            string authorization = BuildObjectAuthorization(settings, url, payloadHash, date, headers);
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
            using var request = new HttpRequestMessage(HttpMethod.Put, url);
            request.Content = new ByteArrayContent(data);
            foreach (var header in headers)
            {
                if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value))
                    request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return new S3Result { Status = response.IsSuccessStatusCode ? S3UploadStatus.Success : S3UploadStatus.NetworkError,
                HttpStatusCode = (long)response.StatusCode, Message = "HTTP acceptance only; no remote byte verification." };
        }

        private static string BuildObjectAuthorization(S3UploadSettings settings, string url, string payloadHash,
            string date, Dictionary<string, string> headers)
        {
            // The legacy convenience signer assumes '/'. Object PUTs must sign their actual escaped path.
            string canonical = BuildCanonicalRequest("PUT", new Uri(url).AbsolutePath, "", headers, payloadHash);
            string signature = CalculateSignature(settings.ResolvedSecretKey, date, settings.Region,
                BuildStringToSign(date, settings.Region, canonical));
            return $"{Algorithm} Credential={settings.ResolvedAccessKey}/{date.Substring(0, 8)}/{settings.Region}/{ServiceName}/{Terminator}, SignedHeaders={BuildSignedHeaders(headers)}, Signature={signature}";
        }
    }
}
