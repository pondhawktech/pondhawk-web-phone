// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pondhawk.Phone.Provisioning;

/// <summary>AWS credentials: a role's, on EC2.</summary>
/// <param name="AccessKey">The access key id.</param>
/// <param name="SecretKey">The secret access key.</param>
/// <param name="SessionToken">The session token of temporary credentials, such as a role's.</param>
internal sealed record AwsCredentials(string AccessKey, string SecretKey, string? SessionToken)
{
    /// <summary>Without the secret, which must never reach a log.</summary>
    public override string ToString() => "AwsCredentials { *** }";
}

/// <summary>
/// The proof the PBX's provisioning service asks for: a signed <c>sts:GetCallerIdentity</c> request, which the service
/// sends to AWS itself to learn the caller's role. Nothing is sent to AWS here. One proof is good for one request.
/// </summary>
internal static class StsProof
{
    private const string Body = "Action=GetCallerIdentity&Version=2011-06-15";
    private const string ContentType = "application/x-www-form-urlencoded; charset=utf-8";

    /// <summary>The value of the <c>Authorization</c> header for the provisioning service.</summary>
    public static string Create(AwsCredentials credentials, string region, string serverId, DateTimeOffset now)
    {
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["content-type"] = ContentType,
            ["host"] = $"sts.{region}.amazonaws.com",
            ["x-pondhawk-nonce"] = nonce,
            ["x-pondhawk-server"] = serverId,
        };

        if (credentials.SessionToken is { } token)
        {
            headers["x-amz-security-token"] = token;
        }

        var (authorization, date) = SigV4.Sign("POST", "/", headers, Body, region, "sts", credentials, now);

        var sent = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Authorization"] = authorization,
            ["X-Amz-Date"] = date,
            ["X-Pondhawk-Server"] = serverId,
            ["X-Pondhawk-Nonce"] = nonce,
            ["Content-Type"] = ContentType,
        };

        if (credentials.SessionToken is { } session)
        {
            sent["X-Amz-Security-Token"] = session;
        }

        return "Pondhawk-STS " + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(sent, ProvisioningJson.Default.DictionaryStringString));
    }
}

/// <summary>AWS Signature Version 4, for a request without a query string.</summary>
internal static class SigV4
{
    /// <summary>Signs. <paramref name="headers"/> are lower-case names; <c>x-amz-date</c> is added to them.</summary>
    /// <returns>The <c>Authorization</c> header, and the <c>X-Amz-Date</c> it signed.</returns>
    public static (string Authorization, string Date) Sign(
        string method,
        string path,
        SortedDictionary<string, string> headers,
        string body,
        string region,
        string service,
        AwsCredentials credentials,
        DateTimeOffset now)
    {
        var date = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = date[..8];
        headers["x-amz-date"] = date;

        var signedHeaders = string.Join(';', headers.Keys);
        var canonical = string.Join(
            '\n',
            method,
            path,
            "",
            string.Concat(headers.Select(h => $"{h.Key}:{h.Value.Trim()}\n")),
            signedHeaders,
            Hex(SHA256.HashData(Encoding.UTF8.GetBytes(body))));

        var scope = $"{day}/{region}/{service}/aws4_request";
        var toSign = $"AWS4-HMAC-SHA256\n{date}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";

        var key = Encoding.UTF8.GetBytes("AWS4" + credentials.SecretKey);
        foreach (var part in new[] { day, region, service, "aws4_request" })
        {
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
        }

        var signature = Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));
        return ($"AWS4-HMAC-SHA256 Credential={credentials.AccessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}", date);
    }

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
