using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;

namespace Com.Scheherazade.Common.AsyncResourceLoader.Editor.Tests
{
    public sealed class CatalogS3SigningTests
    {
        [Test]
        public void ObjectSignatureIncludesEscapedBucketKeyAndEndpointPort()
        {
            // Dummy fixture credentials, never serialized or sent. Expected signature independently calculated with Python hashlib/hmac.
            var settings = new S3UploadSettings { UseEnvironmentCredentials = false, AccessKey = "test-access", SecretKey = "test-secret", Region = "us-east-1" };
            var hash = "039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81";
            var headers = new Dictionary<string, string> { { "content-type", "application/octet-stream" },
                { "host", "store.example.invalid:9443" }, { "x-amz-content-sha256", hash }, { "x-amz-date", "20261112T120000Z" } };
            MethodInfo method = typeof(S3Uploader).GetMethod("BuildObjectAuthorization", BindingFlags.Static | BindingFlags.NonPublic);
            var result = (string)method.Invoke(null, new object[] { settings, "https://store.example.invalid:9443/catalog-bucket/releases/test%20file.bytes", hash, "20261112T120000Z", headers });
            StringAssert.Contains("Credential=test-access/20261112/us-east-1/s3/aws4_request", result);
            StringAssert.EndsWith("Signature=8692420ab0f45e2d2f2006a951b89050235ca25843c051a7a685dd56ca077c95", result);
        }
    }
}
