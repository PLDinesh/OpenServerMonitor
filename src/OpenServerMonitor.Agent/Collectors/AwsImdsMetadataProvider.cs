using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;

namespace OpenServerMonitor.Agent.Collectors;

public sealed record AwsEc2Metadata(string? InstanceId, string? Region, string? InstanceType);

/// <summary>
/// Queries AWS EC2 IMDSv2 with a short 200ms timeout. Silently ignored on-prem.
/// </summary>
public sealed class AwsImdsMetadataProvider(HttpClient httpClient, ILogger<AwsImdsMetadataProvider> logger)
{
    private const string ImdsBaseUrl = "http://169.254.169.254/latest";
    private bool _queried;
    private AwsEc2Metadata? _cached;

    public async Task<AwsEc2Metadata?> GetMetadataAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (!enabled) return null;
        if (_queried) return _cached;

        _queried = true;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromMilliseconds(200));

            using var tokenReq = new HttpRequestMessage(HttpMethod.Put, $"{ImdsBaseUrl}/api/token");
            tokenReq.Headers.Add("X-aws-ec2-metadata-token-ttl-seconds", "300");
            using var tokenResp = await httpClient.SendAsync(tokenReq, cts.Token);
            if (!tokenResp.IsSuccessStatusCode)
                return null;

            var token = await tokenResp.Content.ReadAsStringAsync(cts.Token);
            if (string.IsNullOrWhiteSpace(token))
                return null;

            var instanceId = await GetFieldAsync("meta-data/instance-id", token, cts.Token);
            var region = await GetFieldAsync("meta-data/placement/region", token, cts.Token);
            var instanceType = await GetFieldAsync("meta-data/instance-type", token, cts.Token);

            _cached = new AwsEc2Metadata(instanceId, region, instanceType);
            logger.LogInformation("Detected AWS EC2 metadata: InstanceId={InstanceId}, Region={Region}, Type={Type}",
                instanceId, region, instanceType);
            return _cached;
        }
        catch
        {
            // Silently ignore on-prem or when IMDS is unreachable.
            return null;
        }
    }

    private async Task<string?> GetFieldAsync(string path, string token, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{ImdsBaseUrl}/{path}");
        req.Headers.Add("X-aws-ec2-metadata-token", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        using var resp = await httpClient.SendAsync(req, ct);
        return resp.IsSuccessStatusCode ? (await resp.Content.ReadAsStringAsync(ct)).Trim() : null;
    }
}
