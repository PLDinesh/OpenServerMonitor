using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using OpenServerMonitor.Shared;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.WebApi.Services;

[Authorize]
public sealed class NotificationsHub : Hub
{
    public async Task Ping()
    {
        await Clients.Caller.SendAsync("Pong", DateTime.UtcNow);
    }
}

/// <summary>
/// Listens on PostgreSQL LISTEN/NOTIFY channel and broadcasts real-time alerts to SignalR clients.
/// </summary>
public sealed class PostgresAlertListenerWorker(
    IConfiguration configuration,
    IHubContext<NotificationsHub> hubContext,
    ILogger<PostgresAlertListenerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connStr = configuration.GetConnectionString("DefaultConnection")
            ?? "Host=localhost;Port=5432;Database=openservermonitor;Username=osm;Password=osm_dev_password";

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var conn = new NpgsqlConnection(connStr);
                await conn.OpenAsync(stoppingToken);

                conn.Notification += async (_, args) =>
                {
                    try
                    {
                        var payload = JsonSerializer.Deserialize<AlertNotificationPayload>(args.Payload);
                        if (payload is not null)
                        {
                            await hubContext.Clients.All.SendAsync("ReceiveAlert", payload, stoppingToken);
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Failed to broadcast alert payload");
                    }
                };

                await using (var cmd = new NpgsqlCommand($"LISTEN {Constants.AlertNotifyChannel};", conn))
                {
                    await cmd.ExecuteNonQueryAsync(stoppingToken);
                }

                logger.LogInformation("Listening on PostgreSQL channel '{Channel}' for real-time alerts", Constants.AlertNotifyChannel);

                while (!stoppingToken.IsCancellationRequested)
                {
                    await conn.WaitAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "PostgreSQL alert listener disconnected; reconnecting in 5s...");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}

public static class InstallerCatalogHelper
{
    public static bool IsSafeFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (fileName.Contains("..") || fileName.Contains('/') || fileName.Contains('\\')) return false;
        return string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal);
    }

    public static string ComputeSha256Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
