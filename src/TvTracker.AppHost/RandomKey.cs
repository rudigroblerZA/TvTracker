using System.Buffers.Text;
using System.Security.Cryptography;
using Aspire.Hosting.Publishing;

/// <summary>
/// A parameter's made-up value: 32 random bytes, base64url, which is what a VAPID private key is (browser push).
/// </summary>
internal sealed class RandomKey : ParameterDefault
{
    public override string GetDefaultValue() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    // Only for running locally: a published deployment is given its key.
    public override void WriteToManifest(ManifestPublishingContext context) => throw new NotSupportedException();
}
