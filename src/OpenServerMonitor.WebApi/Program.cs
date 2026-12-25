using System.Security.Claims;
using System.Text;
using System.Text.Json;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MimeKit;
using NLog;
using NLog.Web;
using OpenServerMonitor.Data;
using OpenServerMonitor.Data.Entities;
using OpenServerMonitor.Shared;
using OpenServerMonitor.Shared.Crypto;
using OpenServerMonitor.Shared.Models;
using OpenServerMonitor.WebApi.Services;

var nlogLogger = LogManager.Setup().LoadConfigurationFromAppSettings().GetCurrentClassLogger();
try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Logging.ClearProviders();
    builder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace);
    builder.Host.UseNLog();

    builder.Services.AddWindowsService(o => o.ServiceName = "OpenServerMonitor WebApi");
builder.Services.AddSystemd();

var connStr = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=openservermonitor;Username=osm;Password=osm_dev_password";
var readOnlyConnStr = builder.Configuration.GetConnectionString("ReadOnly") ?? connStr;

builder.Services.AddDbContext<OpenServerMonitorDbContext>(options =>
    options.UseNpgsql(connStr));

builder.Services.AddDataProtection()
    .SetApplicationName(Constants.ApplicationName)
    .PersistKeysToDbContext<OpenServerMonitorDbContext>();

var jwtOpts = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
if (string.IsNullOrWhiteSpace(jwtOpts.SigningKey) || jwtOpts.SigningKey.Length < 32)
{
    jwtOpts.SigningKey = Environment.GetEnvironmentVariable("OSM_JWT_SIGNING_KEY")
        ?? "OpenServerMonitor-Dev-Only-Change-In-Production-Key-2026!";
}
builder.Services.AddSingleton(jwtOpts);
builder.Services.AddSingleton<JwtTokenService>();
builder.Services.AddScoped<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtOpts.Issuer,
            ValidAudience = jwtOpts.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOpts.SigningKey))
        };
        // Support SignalR WebSocket access_token query string
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs/notifications"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Constants.PolicyReadOnly, p => p.RequireRole(Constants.RoleReadOnly, Constants.RolePowerUser, Constants.RoleAdmin))
    .AddPolicy(Constants.PolicyPowerUser, p => p.RequireRole(Constants.RolePowerUser, Constants.RoleAdmin))
    .AddPolicy(Constants.PolicyAdmin, p => p.RequireRole(Constants.RoleAdmin));

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.AllowAnyHeader()
              .AllowAnyMethod()
              .SetIsOriginAllowed(_ => true)
              .AllowCredentials();
    });
});

builder.Services.AddSignalR();
builder.Services.AddHostedService<PostgresAlertListenerWorker>();

var app = builder.Build();

// Ensure schema & handle CLI --reset-admin-password
var resetAdmin = args.Any(a => string.Equals(a, "--reset-admin-password", StringComparison.OrdinalIgnoreCase));
var explicitPassword = GetArgValue(args, "--password");

await InitializeAndSeedAsync(app.Services, resetAdmin, explicitPassword, app.Logger);
if (resetAdmin)
    return 0;

app.UseCors();
var bundledWebIndex = Path.Combine(app.Environment.ContentRootPath, "wwwroot", "index.html");
var hasBundledWebUi = File.Exists(bundledWebIndex);
if (hasBundledWebUi)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}
app.UseAuthentication();
app.UseAuthorization();

// Health check
app.MapGet("/health", async (OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var ok = await db.Database.CanConnectAsync(ct);
    return Results.Json(new { status = ok ? "healthy" : "unhealthy" },
        statusCode: ok ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
});

// SignalR Hub
app.MapHub<NotificationsHub>("/hubs/notifications");

// ===== Auth Endpoints =====
var authGroup = app.MapGroup("/api/v1/auth");

authGroup.MapPost("/login", async (LoginRequest req, OpenServerMonitorDbContext db, IPasswordHasher<AppUser> hasher, JwtTokenService jwt, CancellationToken ct) =>
{
    var email = req.Email.Trim().ToLowerInvariant();
    var user = await db.AppUsers.FirstOrDefaultAsync(u => u.Email.ToLower() == email && u.IsActive, ct);
    if (user is null)
        return Results.Unauthorized();

    var verify = hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password);
    if (verify == PasswordVerificationResult.Failed)
        return Results.Unauthorized();

    user.LastLoginAtUtc = DateTime.UtcNow;
    await db.SaveChangesAsync(ct);

    return Results.Ok(new
    {
        token = jwt.CreateToken(user),
        user = new { user.Id, user.Email, user.DisplayName, role = user.Role.ToString() }
    });
});

authGroup.MapGet("/me", async (ClaimsPrincipal principal, OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var uid = GetUserId(principal);
    if (uid is null) return Results.Unauthorized();
    var user = await db.AppUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid.Value, ct);
    if (user is null) return Results.Unauthorized();
    return Results.Ok(new { user.Id, user.Email, user.DisplayName, role = user.Role.ToString() });
}).RequireAuthorization();

authGroup.MapPost("/accept-invite", async (AcceptInviteRequest req, OpenServerMonitorDbContext db, IPasswordHasher<AppUser> hasher, CancellationToken ct) =>
{
    var tokenHash = PasswordGenerator.HashToken(req.Token.Trim());
    var invite = await db.UserInvites.FirstOrDefaultAsync(i => i.TokenHash == tokenHash && i.AcceptedAtUtc == null, ct);
    if (invite is null || invite.ExpiresAtUtc < DateTime.UtcNow)
        return Results.BadRequest(new { error = "Invalid or expired invite token." });

    var user = new AppUser
    {
        Email = invite.Email,
        DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? invite.Email : req.DisplayName.Trim(),
        Role = invite.Role,
        IsActive = true
    };
    user.PasswordHash = hasher.HashPassword(user, req.Password);
    invite.AcceptedAtUtc = DateTime.UtcNow;

    db.AppUsers.Add(user);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { message = "Account created. You can now sign in." });
});

authGroup.MapPost("/change-password", async (ChangePasswordRequest req, ClaimsPrincipal principal, OpenServerMonitorDbContext db, IPasswordHasher<AppUser> hasher, CancellationToken ct) =>
{
    var uid = GetUserId(principal);
    if (uid is null) return Results.Unauthorized();
    var user = await db.AppUsers.FirstOrDefaultAsync(u => u.Id == uid.Value, ct);
    if (user is null) return Results.Unauthorized();

    if (hasher.VerifyHashedPassword(user, user.PasswordHash, req.CurrentPassword) == PasswordVerificationResult.Failed)
        return Results.BadRequest(new { error = "Current password is incorrect." });

    user.PasswordHash = hasher.HashPassword(user, req.NewPassword);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { message = "Password updated." });
}).RequireAuthorization();

// ===== Groups Endpoints =====
var groupsApi = app.MapGroup("/api/v1/groups").RequireAuthorization(Constants.PolicyReadOnly);

groupsApi.MapGet("/", async (OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var groups = await db.ServerGroups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(ct);
    var agents = await db.Agents.AsNoTracking().OrderBy(a => a.DisplayName).ToListAsync(ct);

    var grouped = groups.Select(g => new
    {
        g.Id,
        g.Name,
        g.Description,
        g.Tag,
        servers = agents.Where(a => a.GroupId == g.Id).Select(MapAgentSummary)
    }).ToList();

    var ungrouped = agents.Where(a => a.GroupId == null).Select(MapAgentSummary).ToList();

    return Results.Ok(new { groups = grouped, ungrouped });
});

groupsApi.MapPost("/", async (UpsertGroupRequest req, OpenServerMonitorDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
{
    var group = new ServerGroup
    {
        Name = req.Name.Trim(),
        Description = req.Description?.Trim(),
        Tag = req.Tag?.Trim()
    };
    db.ServerGroups.Add(group);
    await WriteAuditAsync(db, principal, "CreateGroup", "ServerGroup", group.Id.ToString(), group.Name, ct);
    await db.SaveChangesAsync(ct);
    return Results.Created($"/api/v1/groups/{group.Id}", group);
}).RequireAuthorization(Constants.PolicyPowerUser);

groupsApi.MapPut("/{id:guid}", async (Guid id, UpsertGroupRequest req, OpenServerMonitorDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
{
    var group = await db.ServerGroups.FirstOrDefaultAsync(g => g.Id == id, ct);
    if (group is null) return Results.NotFound();
    group.Name = req.Name.Trim();
    group.Description = req.Description?.Trim();
    group.Tag = req.Tag?.Trim();
    await WriteAuditAsync(db, principal, "UpdateGroup", "ServerGroup", id.ToString(), group.Name, ct);
    await db.SaveChangesAsync(ct);
    return Results.Ok(group);
}).RequireAuthorization(Constants.PolicyPowerUser);

groupsApi.MapDelete("/{id:guid}", async (Guid id, OpenServerMonitorDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
{
    var group = await db.ServerGroups.FirstOrDefaultAsync(g => g.Id == id, ct);
    if (group is null) return Results.NotFound();
    db.ServerGroups.Remove(group);
    await WriteAuditAsync(db, principal, "DeleteGroup", "ServerGroup", id.ToString(), group.Name, ct);
    await db.SaveChangesAsync(ct);
    return Results.NoContent();
}).RequireAuthorization(Constants.PolicyPowerUser);

// ===== Servers / Agents Endpoints =====
var serversApi = app.MapGroup("/api/v1/servers").RequireAuthorization(Constants.PolicyReadOnly);

serversApi.MapGet("/", async (OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var list = await db.Agents.AsNoTracking()
        .Include(x => x.Group)
        .OrderBy(x => x.DisplayName)
        .ToListAsync(ct);

    return Results.Ok(list.Select(a => new
    {
        a.Id, a.Hostname, a.DisplayName,
        osType = a.OsType.ToString(), a.OsVersion, a.Architecture, a.AgentVersion,
        status = a.Status.ToString(), a.LastSeenUtc,
        a.GroupId, groupName = a.Group?.Name,
        a.CollectionIntervalSeconds, a.ConfigVersion,
        excludedDisks = ParseList(a.ExcludedDisksJson),
        a.LogCollectionEnabled, minLogLevel = a.MinLogLevel.ToString(),
        logChannels = ParseList(a.LogChannelsJson),
        a.AwsInstanceId, a.AwsRegion, a.AwsInstanceType,
        isAws = !string.IsNullOrWhiteSpace(a.AwsInstanceId),
        a.CpuAlertThreshold, a.MemoryAlertThreshold, a.DiskAlertThreshold,
        hasGoogleChatWebhook = !string.IsNullOrWhiteSpace(a.GoogleChatWebhookEncrypted),
        hasTeamsWebhook = !string.IsNullOrWhiteSpace(a.TeamsWebhookEncrypted),
        a.EmailAlertsEnabled, a.EmailRecipients,
        a.PublicKey, hasPendingKey = !string.IsNullOrWhiteSpace(a.PendingPublicKey),
        a.KeyRotatedAtUtc, a.IsActive, a.CreatedAtUtc
    }));
});

serversApi.MapGet("/{id:guid}", async (Guid id, OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var a = await db.Agents.AsNoTracking().Include(x => x.Group).FirstOrDefaultAsync(x => x.Id == id, ct);
    if (a is null) return Results.NotFound();
    return Results.Ok(new
    {
        a.Id, a.Hostname, a.DisplayName,
        osType = a.OsType.ToString(), a.OsVersion, a.Architecture, a.AgentVersion,
        status = a.Status.ToString(), a.LastSeenUtc,
        a.GroupId, groupName = a.Group?.Name,
        a.CollectionIntervalSeconds, a.ConfigVersion,
        excludedDisks = ParseList(a.ExcludedDisksJson),
        a.LogCollectionEnabled, minLogLevel = a.MinLogLevel.ToString(),
        logChannels = ParseList(a.LogChannelsJson),
        a.AwsInstanceId, a.AwsRegion, a.AwsInstanceType,
        a.CpuAlertThreshold, a.MemoryAlertThreshold, a.DiskAlertThreshold,
        hasGoogleChatWebhook = !string.IsNullOrWhiteSpace(a.GoogleChatWebhookEncrypted),
        hasTeamsWebhook = !string.IsNullOrWhiteSpace(a.TeamsWebhookEncrypted),
        a.EmailAlertsEnabled, a.EmailRecipients,
        a.PublicKey, hasPendingKey = !string.IsNullOrWhiteSpace(a.PendingPublicKey),
        a.KeyRotatedAtUtc, a.IsActive, a.CreatedAtUtc
    });
});

serversApi.MapPost("/", async (RegisterServerRequest req, OpenServerMonitorDbContext db, IDataProtectionProvider dp, ClaimsPrincipal principal, CancellationToken ct) =>
{
    if (!Ed25519KeyHelper.IsValidPublicKey(req.PublicKey))
        return Results.BadRequest(new { error = "Invalid Ed25519 Base64 public key." });

    var protector = dp.CreateProtector("OpenServerMonitor.Secrets");
    var agent = new Agent
    {
        Hostname = req.Hostname.Trim(),
        DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? req.Hostname.Trim() : req.DisplayName.Trim(),
        PublicKey = req.PublicKey.Trim(),
        GroupId = req.GroupId,
        CollectionIntervalSeconds = Math.Max(5, req.CollectionIntervalSeconds ?? Constants.DefaultCollectionIntervalSeconds),
        ExcludedDisksJson = JsonSerializer.Serialize(req.ExcludedDisks ?? []),
        CpuAlertThreshold = req.CpuAlertThreshold ?? Constants.DefaultCpuAlertThreshold,
        MemoryAlertThreshold = req.MemoryAlertThreshold ?? Constants.DefaultMemoryAlertThreshold,
        DiskAlertThreshold = req.DiskAlertThreshold ?? Constants.DefaultDiskAlertThreshold,
        GoogleChatWebhookEncrypted = string.IsNullOrWhiteSpace(req.GoogleChatWebhook) ? null : protector.Protect(req.GoogleChatWebhook.Trim()),
        TeamsWebhookEncrypted = string.IsNullOrWhiteSpace(req.TeamsWebhook) ? null : protector.Protect(req.TeamsWebhook.Trim()),
        EmailAlertsEnabled = req.EmailAlertsEnabled,
        EmailRecipients = req.EmailRecipients?.Trim()
    };

    db.Agents.Add(agent);
    await WriteAuditAsync(db, principal, "RegisterAgent", "Agent", agent.Id.ToString(), agent.Hostname, ct);
    await db.SaveChangesAsync(ct);
    return Results.Created($"/api/v1/servers/{agent.Id}", MapAgentSummary(agent));
}).RequireAuthorization(Constants.PolicyPowerUser);

serversApi.MapPut("/{id:guid}", async (Guid id, UpdateServerRequest req, OpenServerMonitorDbContext db, IDataProtectionProvider dp, ClaimsPrincipal principal, CancellationToken ct) =>
{
    var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == id, ct);
    if (agent is null) return Results.NotFound();

    var protector = dp.CreateProtector("OpenServerMonitor.Secrets");
    if (!string.IsNullOrWhiteSpace(req.DisplayName)) agent.DisplayName = req.DisplayName.Trim();
    if (req.GroupId.HasValue || req.ClearGroup) agent.GroupId = req.ClearGroup ? null : req.GroupId;
    if (req.CollectionIntervalSeconds.HasValue) agent.CollectionIntervalSeconds = Math.Max(5, req.CollectionIntervalSeconds.Value);
    if (req.ExcludedDisks is not null) agent.ExcludedDisksJson = JsonSerializer.Serialize(req.ExcludedDisks);
    if (req.CpuAlertThreshold.HasValue) agent.CpuAlertThreshold = req.CpuAlertThreshold.Value;
    if (req.MemoryAlertThreshold.HasValue) agent.MemoryAlertThreshold = req.MemoryAlertThreshold.Value;
    if (req.DiskAlertThreshold.HasValue) agent.DiskAlertThreshold = req.DiskAlertThreshold.Value;
    if (req.GoogleChatWebhook is not null)
        agent.GoogleChatWebhookEncrypted = string.IsNullOrWhiteSpace(req.GoogleChatWebhook) ? null : protector.Protect(req.GoogleChatWebhook.Trim());
    if (req.TeamsWebhook is not null)
        agent.TeamsWebhookEncrypted = string.IsNullOrWhiteSpace(req.TeamsWebhook) ? null : protector.Protect(req.TeamsWebhook.Trim());
    if (req.EmailAlertsEnabled.HasValue) agent.EmailAlertsEnabled = req.EmailAlertsEnabled.Value;
    if (req.EmailRecipients is not null) agent.EmailRecipients = req.EmailRecipients.Trim();
    if (req.LogCollectionEnabled.HasValue) agent.LogCollectionEnabled = req.LogCollectionEnabled.Value;
    if (!string.IsNullOrWhiteSpace(req.MinLogLevel) && Enum.TryParse<SystemLogLevel>(req.MinLogLevel, true, out var minLvl))
        agent.MinLogLevel = minLvl;
    if (req.LogChannels is not null) agent.LogChannelsJson = JsonSerializer.Serialize(req.LogChannels);

    agent.ConfigVersion++;
    await WriteAuditAsync(db, principal, "UpdateAgent", "Agent", id.ToString(), agent.DisplayName, ct);
    await db.SaveChangesAsync(ct);
    return Results.Ok(MapAgentSummary(agent));
}).RequireAuthorization(Constants.PolicyPowerUser);

serversApi.MapPost("/{id:guid}/rotate-key", async (Guid id, RotateKeyRequest req, OpenServerMonitorDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
{
    if (!Ed25519KeyHelper.IsValidPublicKey(req.NewPublicKey))
        return Results.BadRequest(new { error = "Invalid Ed25519 Base64 public key." });

    var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == id, ct);
    if (agent is null) return Results.NotFound();

    agent.PendingPublicKey = req.NewPublicKey.Trim();
    await WriteAuditAsync(db, principal, "RotateAgentKey", "Agent", id.ToString(), agent.DisplayName, ct);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { message = "Pending public key staged for zero-downtime rotation." });
}).RequireAuthorization(Constants.PolicyPowerUser);

serversApi.MapDelete("/{id:guid}", async (Guid id, OpenServerMonitorDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
{
    var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == id, ct);
    if (agent is null) return Results.NotFound();
    db.Agents.Remove(agent);
    await WriteAuditAsync(db, principal, "DeleteAgent", "Agent", id.ToString(), agent.DisplayName, ct);
    await db.SaveChangesAsync(ct);
    return Results.NoContent();
}).RequireAuthorization(Constants.PolicyPowerUser);

// ===== Metrics Query Endpoints =====
serversApi.MapGet("/{id:guid}/metrics/{type}", async (Guid id, string type, DateTime? from, DateTime? to, OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var toUtc = (to ?? DateTime.UtcNow).ToUniversalTime();
    var fromUtc = (from ?? toUtc.AddHours(-1)).ToUniversalTime();

    return type.ToLowerInvariant() switch
    {
        "cpu" => Results.Ok(await db.CpuMetrics.AsNoTracking()
            .Where(m => m.AgentId == id && m.RecordedAtUtc >= fromUtc && m.RecordedAtUtc <= toUtc)
            .OrderBy(m => m.RecordedAtUtc)
            .Take(1000)
            .ToListAsync(ct)),
        "memory" => Results.Ok(await db.MemoryMetrics.AsNoTracking()
            .Where(m => m.AgentId == id && m.RecordedAtUtc >= fromUtc && m.RecordedAtUtc <= toUtc)
            .OrderBy(m => m.RecordedAtUtc)
            .Take(1000)
            .ToListAsync(ct)),
        "disks" => Results.Ok(await db.DiskMetrics.AsNoTracking()
            .Where(m => m.AgentId == id && m.RecordedAtUtc >= fromUtc && m.RecordedAtUtc <= toUtc)
            .OrderByDescending(m => m.RecordedAtUtc)
            .Take(500)
            .ToListAsync(ct)),
        "network" => Results.Ok(await db.NetworkMetrics.AsNoTracking()
            .Where(m => m.AgentId == id && m.RecordedAtUtc >= fromUtc && m.RecordedAtUtc <= toUtc)
            .OrderBy(m => m.RecordedAtUtc)
            .Take(1000)
            .ToListAsync(ct)),
        "processes" => Results.Ok(await GetLatestProcessesAsync(db, id, fromUtc, toUtc, ct)),
        "sessions" => Results.Ok(await GetLatestSessionsAsync(db, id, fromUtc, toUtc, ct)),
        _ => Results.BadRequest(new { error = $"Unknown metric type '{type}'." })
    };
});

// ===== System Logs (Windows Event Log / Linux journald) Query & Filtered Excel Export =====
serversApi.MapGet("/{id:guid}/metrics/logs", async (
    Guid id,
    DateTime? from,
    DateTime? to,
    string? level,
    string? channel,
    string? source,
    string? q,
    int? limit,
    OpenServerMonitorDbContext db,
    CancellationToken ct) =>
{
    var toUtc = (to ?? DateTime.UtcNow).ToUniversalTime();
    var fromUtc = (from ?? toUtc.AddHours(-24)).ToUniversalTime();
    var maxRows = Math.Clamp(limit ?? 200, 1, 1000);

    var rows = await QuerySystemLogsAsync(db, id, fromUtc, toUtc, level, channel, source, q, maxRows, ct);
    return Results.Ok(rows.Select(l => new
    {
        l.Id,
        l.RecordedAtUtc,
        l.Channel,
        l.Source,
        l.EventId,
        level = l.Level switch
        {
            1 => "Critical",
            2 => "Error",
            3 => "Warning",
            _ => "Information"
        },
        levelCode = l.Level,
        l.Message
    }));
});

serversApi.MapGet("/{id:guid}/metrics/logs/export", async (
    Guid id,
    DateTime? from,
    DateTime? to,
    string? level,
    string? channel,
    string? source,
    string? q,
    OpenServerMonitorDbContext db,
    CancellationToken ct) =>
{
    var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
    if (agent is null) return Results.NotFound();

    var toUtc = (to ?? DateTime.UtcNow).ToUniversalTime();
    var fromUtc = (from ?? toUtc.AddHours(-24)).ToUniversalTime();
    var rows = await QuerySystemLogsAsync(db, id, fromUtc, toUtc, level, channel, source, q, 5000, ct);

    var bytes = ExcelExportService.BuildSystemLogsWorkbook(agent, fromUtc, toUtc, rows);
    var fileName = $"{agent.Hostname}-system-logs-{fromUtc:yyyyMMdd}-{toUtc:yyyyMMdd}.xlsx";
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
});

// ===== System Info / Inventory (CPU, OS, Kernel, Packages, Updates) =====
serversApi.MapGet("/{id:guid}/system-info", async (Guid id, OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var inv = await db.AgentSystemInventories.AsNoTracking().FirstOrDefaultAsync(x => x.AgentId == id, ct);
    if (inv is null)
        return Results.Ok(new { available = false });

    var dto = MapInventoryDto(inv);
    return Results.Ok(new
    {
        available = true,
        dto.CpuModel,
        dto.PhysicalCores,
        dto.LogicalCores,
        dto.OsName,
        dto.OsVersion,
        dto.KernelVersion,
        dto.Architecture,
        dto.UptimeSeconds,
        dto.PackageManager,
        dto.CollectedAtUtc,
        dto.InstalledPackages,
        dto.DeployedUpdates,
        dto.PendingUpdates
    });
});

serversApi.MapGet("/{id:guid}/system-info/export", async (Guid id, OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
    if (agent is null) return Results.NotFound();

    var inv = await db.AgentSystemInventories.AsNoTracking().FirstOrDefaultAsync(x => x.AgentId == id, ct);
    var dto = inv is null ? new SystemInfoDto() : MapInventoryDto(inv);

    var bytes = ExcelExportService.BuildSystemInfoWorkbook(agent, dto);
    var fileName = $"{agent.Hostname}-system-info-{DateTime.UtcNow:yyyyMMdd}.xlsx";
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
});

// ===== Physical Disk Medium Type & S.M.A.R.T. Health =====
serversApi.MapGet("/{id:guid}/disk-health", async (Guid id, OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var row = await db.AgentDiskHealths.AsNoTracking().FirstOrDefaultAsync(x => x.AgentId == id, ct);
    if (row is null)
        return Results.Ok(new { available = false, disks = Array.Empty<PhysicalDiskHealthDto>() });

    List<PhysicalDiskHealthDto> disks;
    try
    {
        disks = JsonSerializer.Deserialize<List<PhysicalDiskHealthDto>>(row.DisksJson) ?? [];
    }
    catch
    {
        disks = [];
    }

    return Results.Ok(new
    {
        available = true,
        collectedAtUtc = row.CollectedAtUtc,
        disks
    });
});

// ===== On-Demand Storage Space Analyzer (WinDirStat-style) =====
serversApi.MapGet("/{id:guid}/disk-analysis", async (Guid id, string? mountPoint, OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var rows = await db.AgentDiskAnalyses.AsNoTracking()
        .Where(x => x.AgentId == id)
        .OrderBy(x => x.MountPoint)
        .ToListAsync(ct);

    var scans = rows.Select(r => new
    {
        scanId = r.Id,
        r.MountPoint,
        status = r.Status.ToString(),
        r.ErrorMessage,
        r.TotalScannedBytes,
        r.TotalFiles,
        r.TotalDirectories,
        r.SkippedDirectories,
        r.IsPartial,
        r.DurationMs,
        r.RequestedAtUtc,
        r.CompletedAtUtc
    }).ToList();

    object? detail = null;
    if (!string.IsNullOrWhiteSpace(mountPoint))
    {
        var match = rows.FirstOrDefault(r => string.Equals(r.MountPoint, mountPoint.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            StorageNodeDto? rootNode = null;
            List<ExtensionStatDto> topExtensions = [];
            List<LargestFileDto> largestFiles = [];
            try { if (!string.IsNullOrWhiteSpace(match.TreeJson) && match.TreeJson != "{}") rootNode = JsonSerializer.Deserialize<StorageNodeDto>(match.TreeJson); } catch { }
            try { topExtensions = JsonSerializer.Deserialize<List<ExtensionStatDto>>(match.ExtensionsJson) ?? []; } catch { }
            try { largestFiles = JsonSerializer.Deserialize<List<LargestFileDto>>(match.LargestFilesJson) ?? []; } catch { }

            detail = new
            {
                scanId = match.Id,
                match.MountPoint,
                status = match.Status.ToString(),
                match.ErrorMessage,
                match.TotalScannedBytes,
                match.TotalFiles,
                match.TotalDirectories,
                match.SkippedDirectories,
                match.IsPartial,
                match.DurationMs,
                match.RequestedAtUtc,
                match.CompletedAtUtc,
                rootNode,
                topExtensions,
                largestFiles
            };
        }
    }

    return Results.Ok(new { scans, detail });
});

serversApi.MapPost("/{id:guid}/disk-analysis", async (
    Guid id,
    TriggerDiskAnalysisRequest req,
    OpenServerMonitorDbContext db,
    ClaimsPrincipal principal,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.MountPoint))
        return Results.BadRequest(new { error = "MountPoint is required." });

    var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
    if (agent is null) return Results.NotFound();

    var mount = req.MountPoint.Trim();
    var existing = await db.AgentDiskAnalyses
        .FirstOrDefaultAsync(x => x.AgentId == id && x.MountPoint == mount, ct);
    if (existing is not null)
    {
        db.AgentDiskAnalyses.Remove(existing);
        await db.SaveChangesAsync(ct);
    }

    var entity = new AgentDiskAnalysis
    {
        Id = Guid.NewGuid(),
        AgentId = id,
        MountPoint = mount.Length > 256 ? mount[..256] : mount,
        Status = DiskAnalysisStatus.Pending,
        MaxDepth = Math.Clamp(req.MaxDepth ?? 4, 1, 6),
        RequestedAtUtc = DateTime.UtcNow,
        UpdatedAtUtc = DateTime.UtcNow
    };
    db.AgentDiskAnalyses.Add(entity);
    await WriteAuditAsync(db, principal, "TriggerDiskAnalysis", "Agent", id.ToString(), $"{agent.DisplayName} ({mount})", ct);
    await db.SaveChangesAsync(ct);

    return Results.Accepted(value: new
    {
        scanId = entity.Id,
        mountPoint = entity.MountPoint,
        status = entity.Status.ToString()
    });
}).RequireAuthorization(Constants.PolicyPowerUser);

serversApi.MapGet("/{id:guid}/disk-analysis/export", async (
    Guid id,
    string mountPoint,
    OpenServerMonitorDbContext db,
    CancellationToken ct) =>
{
    var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
    if (agent is null) return Results.NotFound();

    var match = await db.AgentDiskAnalyses.AsNoTracking()
        .FirstOrDefaultAsync(x => x.AgentId == id && x.MountPoint == mountPoint, ct);
    if (match is null) return Results.NotFound(new { error = "No disk analysis found for this mount point." });

    StorageNodeDto? rootNode = null;
    List<ExtensionStatDto> topExtensions = [];
    List<LargestFileDto> largestFiles = [];
    try { if (!string.IsNullOrWhiteSpace(match.TreeJson) && match.TreeJson != "{}") rootNode = JsonSerializer.Deserialize<StorageNodeDto>(match.TreeJson); } catch { }
    try { topExtensions = JsonSerializer.Deserialize<List<ExtensionStatDto>>(match.ExtensionsJson) ?? []; } catch { }
    try { largestFiles = JsonSerializer.Deserialize<List<LargestFileDto>>(match.LargestFilesJson) ?? []; } catch { }

    var dto = new DiskAnalysisResultDto
    {
        ScanId = match.Id,
        MountPoint = match.MountPoint,
        Status = match.Status,
        ErrorMessage = match.ErrorMessage,
        TotalScannedBytes = match.TotalScannedBytes,
        TotalFiles = match.TotalFiles,
        TotalDirectories = match.TotalDirectories,
        SkippedDirectories = match.SkippedDirectories,
        IsPartial = match.IsPartial,
        DurationMs = match.DurationMs,
        StartedAtUtc = match.RequestedAtUtc,
        CompletedAtUtc = match.CompletedAtUtc ?? match.UpdatedAtUtc,
        RootNode = rootNode,
        TopExtensions = topExtensions,
        LargestFiles = largestFiles
    };

    var bytes = ExcelExportService.BuildDiskAnalysisWorkbook(agent, dto);
    var safeMount = new string(mountPoint.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
    var fileName = $"{agent.Hostname}-disk-analysis-{safeMount}-{DateTime.UtcNow:yyyyMMdd}.xlsx";
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
});

// ===== Services & Scheduled Tasks (Linux systemd / Windows Services + Tasks) =====
serversApi.MapGet("/{id:guid}/services", async (Guid id, OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var row = await db.AgentServicesSnapshots.AsNoTracking().FirstOrDefaultAsync(x => x.AgentId == id, ct);
    if (row is null)
    {
        return Results.Ok(new
        {
            available = false,
            osType = "Unknown",
            taskHistoryEnabled = true,
            services = Array.Empty<ServiceItemDto>(),
            scheduledTasks = Array.Empty<ScheduledTaskDto>()
        });
    }

    List<ServiceItemDto> services;
    List<ScheduledTaskDto> tasks;
    try { services = JsonSerializer.Deserialize<List<ServiceItemDto>>(row.ServicesJson) ?? []; }
    catch { services = []; }
    try { tasks = JsonSerializer.Deserialize<List<ScheduledTaskDto>>(row.ScheduledTasksJson) ?? []; }
    catch { tasks = []; }

    return Results.Ok(new
    {
        available = true,
        osType = row.OsType.ToString(),
        collectedAtUtc = row.CollectedAtUtc,
        taskHistoryEnabled = row.TaskHistoryEnabled,
        services,
        scheduledTasks = tasks
    });
});

serversApi.MapGet("/{id:guid}/services/logs", async (Guid id, string name, OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(name))
        return Results.BadRequest(new { error = "Service name query parameter 'name' is required." });

    var trimmed = name.Trim();
    var req = await db.AgentServiceLogRequests.AsNoTracking()
        .FirstOrDefaultAsync(x => x.AgentId == id && x.ServiceName == trimmed, ct);

    if (req is null)
        return Results.Ok(new { available = false, status = "None", lines = Array.Empty<ServiceLogLineDto>() });

    List<ServiceLogLineDto> lines;
    try { lines = JsonSerializer.Deserialize<List<ServiceLogLineDto>>(req.LogsJson) ?? []; }
    catch { lines = []; }

    return Results.Ok(new
    {
        available = true,
        requestId = req.Id,
        serviceName = req.ServiceName,
        status = req.Status,
        errorMessage = req.ErrorMessage,
        requestedAtUtc = req.RequestedAtUtc,
        completedAtUtc = req.CompletedAtUtc,
        lines
    });
});

// Any authenticated user (ReadOnly, PowerUser, Admin) can fetch read-only service logs.
serversApi.MapPost("/{id:guid}/services/logs", async (
    Guid id,
    FetchServiceLogsRequest req,
    OpenServerMonitorDbContext db,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.ServiceName))
        return Results.BadRequest(new { error = "ServiceName is required." });

    var agentExists = await db.Agents.AsNoTracking().AnyAsync(a => a.Id == id, ct);
    if (!agentExists) return Results.NotFound();

    var trimmed = req.ServiceName.Trim();
    var existing = await db.AgentServiceLogRequests
        .FirstOrDefaultAsync(x => x.AgentId == id && x.ServiceName == trimmed, ct);
    if (existing is not null)
    {
        db.AgentServiceLogRequests.Remove(existing);
        await db.SaveChangesAsync(ct);
    }

    var entity = new AgentServiceLogRequest
    {
        Id = Guid.NewGuid(),
        AgentId = id,
        ServiceName = trimmed.Length > 256 ? trimmed[..256] : trimmed,
        MaxLines = Math.Clamp(req.MaxLines ?? 100, 10, 500),
        Status = "Pending",
        RequestedAtUtc = DateTime.UtcNow,
        UpdatedAtUtc = DateTime.UtcNow
    };
    db.AgentServiceLogRequests.Add(entity);
    await db.SaveChangesAsync(ct);

    return Results.Accepted(value: new
    {
        requestId = entity.Id,
        serviceName = entity.ServiceName,
        status = entity.Status
    });
});

serversApi.MapGet("/{id:guid}/services/export", async (Guid id, OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
    if (agent is null) return Results.NotFound();

    var row = await db.AgentServicesSnapshots.AsNoTracking().FirstOrDefaultAsync(x => x.AgentId == id, ct);
    var snapshot = new ServicesSnapshotDto { OsType = agent.OsType };
    if (row is not null)
    {
        snapshot.OsType = row.OsType;
        snapshot.CollectedAtUtc = row.CollectedAtUtc;
        snapshot.TaskHistoryEnabled = row.TaskHistoryEnabled;
        try { snapshot.Services = JsonSerializer.Deserialize<List<ServiceItemDto>>(row.ServicesJson) ?? []; } catch { }
        try { snapshot.ScheduledTasks = JsonSerializer.Deserialize<List<ScheduledTaskDto>>(row.ScheduledTasksJson) ?? []; } catch { }
    }

    var bytes = ExcelExportService.BuildServicesWorkbook(agent, snapshot);
    var fileName = $"{agent.Hostname}-services-{DateTime.UtcNow:yyyyMMdd}.xlsx";
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
});

// ===== Excel (.xlsx) Export =====
serversApi.MapGet("/{id:guid}/export", async (Guid id, DateTime? from, DateTime? to, OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
    if (agent is null) return Results.NotFound();

    var toUtc = (to ?? DateTime.UtcNow).ToUniversalTime();
    var fromUtc = (from ?? toUtc.AddHours(-24)).ToUniversalTime();

    var cpu = await db.CpuMetrics.AsNoTracking().Where(m => m.AgentId == id && m.RecordedAtUtc >= fromUtc && m.RecordedAtUtc <= toUtc).OrderBy(m => m.RecordedAtUtc).Take(5000).ToListAsync(ct);
    var mem = await db.MemoryMetrics.AsNoTracking().Where(m => m.AgentId == id && m.RecordedAtUtc >= fromUtc && m.RecordedAtUtc <= toUtc).OrderBy(m => m.RecordedAtUtc).Take(5000).ToListAsync(ct);
    var disks = await db.DiskMetrics.AsNoTracking().Where(m => m.AgentId == id && m.RecordedAtUtc >= fromUtc && m.RecordedAtUtc <= toUtc).OrderBy(m => m.RecordedAtUtc).Take(5000).ToListAsync(ct);
    var net = await db.NetworkMetrics.AsNoTracking().Where(m => m.AgentId == id && m.RecordedAtUtc >= fromUtc && m.RecordedAtUtc <= toUtc).OrderBy(m => m.RecordedAtUtc).Take(5000).ToListAsync(ct);
    var procs = await GetLatestProcessesAsync(db, id, fromUtc, toUtc, ct);
    var sess = await GetLatestSessionsAsync(db, id, fromUtc, toUtc, ct);

    List<PhysicalDiskHealthDto>? diskHealth = null;
    var dhRow = await db.AgentDiskHealths.AsNoTracking().FirstOrDefaultAsync(x => x.AgentId == id, ct);
    if (dhRow is not null)
    {
        try { diskHealth = JsonSerializer.Deserialize<List<PhysicalDiskHealthDto>>(dhRow.DisksJson); }
        catch { diskHealth = null; }
    }

    var bytes = ExcelExportService.BuildServerReportWorkbook(agent, fromUtc, toUtc, cpu, mem, disks, net, procs, sess, diskHealth);
    var fileName = $"{agent.Hostname}-{fromUtc:yyyyMMdd}-{toUtc:yyyyMMdd}.xlsx";
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
});

// ===== Installers Endpoints =====
var installersDir = builder.Configuration["Installers:Directory"] ?? Path.Combine(AppContext.BaseDirectory, "installers");
var installersApi = app.MapGroup("/api/v1/installers").RequireAuthorization(Constants.PolicyReadOnly);

installersApi.MapGet("/", () =>
{
    if (!Directory.Exists(installersDir))
        return Results.Ok(new { directory = installersDir, files = Array.Empty<object>() });

    var files = Directory.EnumerateFiles(installersDir)
        .Select(path => new FileInfo(path))
        .OrderBy(fi => fi.Name)
        .Select(fi => new
        {
            name = fi.Name,
            sizeBytes = fi.Length,
            sha256 = InstallerCatalogHelper.ComputeSha256Hex(fi.FullName),
            downloadUrl = $"/api/v1/installers/{Uri.EscapeDataString(fi.Name)}",
            updatedAtUtc = fi.LastWriteTimeUtc
        })
        .ToList();

    return Results.Ok(new { directory = installersDir, files });
});

installersApi.MapGet("/{fileName}", (string fileName) =>
{
    if (!InstallerCatalogHelper.IsSafeFileName(fileName))
        return Results.BadRequest(new { error = "Invalid installer filename." });

    var fullPath = Path.Combine(installersDir, fileName);
    if (!File.Exists(fullPath))
        return Results.NotFound();

    return Results.File(fullPath, "application/octet-stream", fileName);
});

// ===== Admin Endpoints =====
var adminApi = app.MapGroup("/api/v1/admin").RequireAuthorization(Constants.PolicyAdmin);

adminApi.MapGet("/smtp", async (OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var smtp = await db.SmtpConfigurations.AsNoTracking().FirstOrDefaultAsync(ct);
    if (smtp is null) return Results.Ok(new { configured = false });
    return Results.Ok(new
    {
        configured = true,
        smtp.Host, smtp.Port, smtp.UseTls, smtp.Username,
        hasPassword = !string.IsNullOrWhiteSpace(smtp.PasswordEncrypted),
        smtp.FromAddress, smtp.FromName, smtp.UpdatedAtUtc
    });
});

adminApi.MapPut("/smtp", async (UpdateSmtpRequest req, OpenServerMonitorDbContext db, IDataProtectionProvider dp, ClaimsPrincipal principal, CancellationToken ct) =>
{
    var protector = dp.CreateProtector("OpenServerMonitor.Secrets");
    var smtp = await db.SmtpConfigurations.FirstOrDefaultAsync(ct);
    if (smtp is null)
    {
        smtp = new SmtpConfiguration { Id = 1 };
        db.SmtpConfigurations.Add(smtp);
    }

    smtp.Host = req.Host.Trim();
    smtp.Port = req.Port;
    smtp.UseTls = req.UseTls;
    smtp.Username = req.Username?.Trim();
    if (!string.IsNullOrWhiteSpace(req.Password))
        smtp.PasswordEncrypted = protector.Protect(req.Password);
    smtp.FromAddress = req.FromAddress.Trim();
    smtp.FromName = string.IsNullOrWhiteSpace(req.FromName) ? "OpenServerMonitor" : req.FromName.Trim();
    smtp.UpdatedAtUtc = DateTime.UtcNow;

    await WriteAuditAsync(db, principal, "UpdateSmtp", "SmtpConfiguration", "1", smtp.Host, ct);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { message = "SMTP configuration saved." });
});

adminApi.MapPost("/smtp/test", async (TestSmtpRequest req, OpenServerMonitorDbContext db, IDataProtectionProvider dp, CancellationToken ct) =>
{
    var smtp = await db.SmtpConfigurations.AsNoTracking().FirstOrDefaultAsync(ct);
    if (smtp is null || string.IsNullOrWhiteSpace(smtp.Host))
        return Results.BadRequest(new { error = "SMTP is not configured yet." });

    var protector = dp.CreateProtector("OpenServerMonitor.Secrets");
    var msg = new MimeMessage();
    msg.From.Add(new MailboxAddress(smtp.FromName, smtp.FromAddress));
    msg.To.Add(MailboxAddress.Parse(req.ToAddress.Trim()));
    msg.Subject = "[OpenServerMonitor] SMTP Test Email";
    msg.Body = new TextPart("plain") { Text = $"SMTP test email succeeded at {DateTime.UtcNow:u}." };

    using var client = new SmtpClient();
    await client.ConnectAsync(smtp.Host, smtp.Port, smtp.UseTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto, ct);
    if (!string.IsNullOrWhiteSpace(smtp.Username) && !string.IsNullOrWhiteSpace(smtp.PasswordEncrypted))
    {
        await client.AuthenticateAsync(smtp.Username, protector.Unprotect(smtp.PasswordEncrypted), ct);
    }
    await client.SendAsync(new MailKit.SendRequest(msg), ct);
    await client.DisconnectAsync(true, ct);
    return Results.Ok(new { message = $"Test email sent to {req.ToAddress}." });
});

adminApi.MapGet("/users", async (OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var users = await db.AppUsers.AsNoTracking()
        .OrderBy(u => u.Email)
        .Select(u => new { u.Id, u.Email, u.DisplayName, role = u.Role.ToString(), u.IsActive, u.LastLoginAtUtc, u.CreatedAtUtc })
        .ToListAsync(ct);
    return Results.Ok(users);
});

adminApi.MapPost("/users/invite", async (InviteUserRequest req, OpenServerMonitorDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
{
    var rawToken = PasswordGenerator.GenerateSecureRandom(32);
    var invite = new UserInvite
    {
        Email = req.Email.Trim().ToLowerInvariant(),
        Role = Enum.TryParse<UserRole>(req.Role, true, out var r) ? r : UserRole.ReadOnly,
        TokenHash = PasswordGenerator.HashToken(rawToken),
        ExpiresAtUtc = DateTime.UtcNow.AddDays(3),
        InvitedByUserId = GetUserId(principal) ?? Guid.Empty
    };
    db.UserInvites.Add(invite);
    await WriteAuditAsync(db, principal, "InviteUser", "UserInvite", invite.Id.ToString(), invite.Email, ct);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { invite.Id, invite.Email, role = invite.Role.ToString(), token = rawToken, invite.ExpiresAtUtc });
});

adminApi.MapPut("/users/{id:guid}/role", async (Guid id, UpdateRoleRequest req, OpenServerMonitorDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
{
    var user = await db.AppUsers.FirstOrDefaultAsync(u => u.Id == id, ct);
    if (user is null) return Results.NotFound();
    if (!Enum.TryParse<UserRole>(req.Role, true, out var role))
        return Results.BadRequest(new { error = "Invalid role." });
    user.Role = role;
    await WriteAuditAsync(db, principal, "UpdateUserRole", "AppUser", id.ToString(), $"{user.Email} -> {role}", ct);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { user.Id, user.Email, role = user.Role.ToString() });
});

adminApi.MapPut("/users/{id:guid}/status", async (Guid id, UpdateUserStatusRequest req, OpenServerMonitorDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
{
    var currentUserId = GetUserId(principal);
    if (currentUserId == id && !req.IsActive)
        return Results.BadRequest(new { error = "You cannot deactivate your own account." });

    var user = await db.AppUsers.FirstOrDefaultAsync(u => u.Id == id, ct);
    if (user is null) return Results.NotFound();

    user.IsActive = req.IsActive;
    await WriteAuditAsync(db, principal, req.IsActive ? "ActivateUser" : "DeactivateUser", "AppUser", id.ToString(), user.Email, ct);
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { user.Id, user.Email, user.IsActive });
});

adminApi.MapGet("/invites", async (OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var invites = await db.UserInvites.AsNoTracking()
        .Where(i => i.AcceptedAtUtc == null)
        .OrderByDescending(i => i.CreatedAtUtc)
        .Select(i => new { i.Id, i.Email, role = i.Role.ToString(), i.ExpiresAtUtc, i.CreatedAtUtc })
        .ToListAsync(ct);
    return Results.Ok(invites);
});

adminApi.MapDelete("/invites/{id:guid}", async (Guid id, OpenServerMonitorDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
{
    var invite = await db.UserInvites.FirstOrDefaultAsync(i => i.Id == id, ct);
    if (invite is null) return Results.NotFound();
    db.UserInvites.Remove(invite);
    await WriteAuditAsync(db, principal, "RevokeInvite", "UserInvite", id.ToString(), invite.Email, ct);
    await db.SaveChangesAsync(ct);
    return Results.NoContent();
});

adminApi.MapGet("/audit-logs", async (OpenServerMonitorDbContext db, CancellationToken ct) =>
{
    var logs = await db.AuditLogs.AsNoTracking()
        .OrderByDescending(l => l.OccurredAtUtc)
        .Take(200)
        .ToListAsync(ct);
    return Results.Ok(logs);
});

if (hasBundledWebUi)
{
    app.MapFallbackToFile("index.html");
}

    await app.RunAsync();
    return 0;
}
catch (Exception ex)
{
    nlogLogger.Error(ex, "OpenServerMonitor WebApi terminated unexpectedly.");
    throw;
}
finally
{
    LogManager.Shutdown();
}

static object MapAgentSummary(Agent a) => new
{
    a.Id, a.Hostname, a.DisplayName,
    osType = a.OsType.ToString(), a.OsVersion, a.Architecture,
    status = a.Status.ToString(), a.LastSeenUtc, a.GroupId,
    isAws = !string.IsNullOrWhiteSpace(a.AwsInstanceId),
    a.AwsRegion, a.AwsInstanceType
};

static List<string> ParseList(string? json)
{
    if (string.IsNullOrWhiteSpace(json)) return [];
    try { return JsonSerializer.Deserialize<List<string>>(json) ?? []; }
    catch { return []; }
}

static SystemInfoDto MapInventoryDto(AgentSystemInventory inv) => new()
{
    CpuModel = inv.CpuModel,
    PhysicalCores = inv.PhysicalCores,
    LogicalCores = inv.LogicalCores,
    OsName = inv.OsName,
    OsVersion = inv.OsVersion,
    KernelVersion = inv.KernelVersion,
    Architecture = inv.Architecture,
    UptimeSeconds = inv.UptimeSeconds,
    PackageManager = inv.PackageManager,
    CollectedAtUtc = inv.CollectedAtUtc,
    InstalledPackages = SafeDeserialize<InstalledPackageDto>(inv.InstalledPackagesJson),
    DeployedUpdates = SafeDeserialize<DeployedUpdateDto>(inv.DeployedUpdatesJson),
    PendingUpdates = SafeDeserialize<PendingUpdateDto>(inv.PendingUpdatesJson)
};

static List<T> SafeDeserialize<T>(string? json)
{
    if (string.IsNullOrWhiteSpace(json)) return [];
    try { return JsonSerializer.Deserialize<List<T>>(json) ?? []; }
    catch { return []; }
}

static async Task<List<ProcessMetric>> GetLatestProcessesAsync(OpenServerMonitorDbContext db, Guid id, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
{
    var latestTs = await db.ProcessMetrics.AsNoTracking()
        .Where(m => m.AgentId == id && m.RecordedAtUtc >= fromUtc && m.RecordedAtUtc <= toUtc)
        .OrderByDescending(m => m.RecordedAtUtc)
        .Select(m => (DateTime?)m.RecordedAtUtc)
        .FirstOrDefaultAsync(ct);
    if (latestTs is null) return [];
    return await db.ProcessMetrics.AsNoTracking()
        .Where(m => m.AgentId == id && m.RecordedAtUtc == latestTs.Value)
        .OrderByDescending(m => m.CpuPercent)
        .ThenByDescending(m => m.WorkingSetBytes)
        .ToListAsync(ct);
}

static async Task<List<SystemLogEntry>> QuerySystemLogsAsync(
    OpenServerMonitorDbContext db,
    Guid agentId,
    DateTime fromUtc,
    DateTime toUtc,
    string? level,
    string? channel,
    string? source,
    string? q,
    int maxRows,
    CancellationToken ct)
{
    var query = db.SystemLogEntries.AsNoTracking()
        .Where(l => l.AgentId == agentId && l.RecordedAtUtc >= fromUtc && l.RecordedAtUtc <= toUtc);

    if (!string.IsNullOrWhiteSpace(level) && !string.Equals(level, "All", StringComparison.OrdinalIgnoreCase))
    {
        if (Enum.TryParse<SystemLogLevel>(level, true, out var parsedLevel))
        {
            var code = (int)parsedLevel;
            query = query.Where(l => l.Level == code);
        }
    }

    if (!string.IsNullOrWhiteSpace(channel))
    {
        var ch = channel.Trim().ToLowerInvariant();
        query = query.Where(l => l.Channel.ToLower().Contains(ch));
    }

    if (!string.IsNullOrWhiteSpace(source))
    {
        var src = source.Trim().ToLowerInvariant();
        query = query.Where(l => l.Source.ToLower().Contains(src));
    }

    if (!string.IsNullOrWhiteSpace(q))
    {
        var term = q.Trim().ToLowerInvariant();
        query = query.Where(l => l.Message.ToLower().Contains(term) || l.Source.ToLower().Contains(term));
    }

    return await query.OrderByDescending(l => l.RecordedAtUtc).Take(maxRows).ToListAsync(ct);
}

static async Task<List<SessionMetric>> GetLatestSessionsAsync(OpenServerMonitorDbContext db, Guid id, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
{
    var latestTs = await db.SessionMetrics.AsNoTracking()
        .Where(m => m.AgentId == id && m.RecordedAtUtc >= fromUtc && m.RecordedAtUtc <= toUtc)
        .OrderByDescending(m => m.RecordedAtUtc)
        .Select(m => (DateTime?)m.RecordedAtUtc)
        .FirstOrDefaultAsync(ct);
    if (latestTs is null) return [];
    return await db.SessionMetrics.AsNoTracking()
        .Where(m => m.AgentId == id && m.RecordedAtUtc == latestTs.Value)
        .ToListAsync(ct);
}

static Guid? GetUserId(ClaimsPrincipal principal)
{
    var raw = principal.FindFirstValue("uid") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
    return Guid.TryParse(raw, out var id) ? id : null;
}

static Task WriteAuditAsync(OpenServerMonitorDbContext db, ClaimsPrincipal principal, string action, string targetType, string targetId, string details, CancellationToken ct)
{
    db.AuditLogs.Add(new AuditLog
    {
        UserId = GetUserId(principal),
        UserEmail = principal.FindFirstValue(ClaimTypes.Email) ?? principal.Identity?.Name ?? "unknown",
        Action = action,
        TargetType = targetType,
        TargetId = targetId,
        Details = details
    });
    return Task.CompletedTask;
}

static string? GetArgValue(string[] arguments, string flag)
{
    for (var i = 0; i < arguments.Length - 1; i++)
    {
        if (string.Equals(arguments[i], flag, StringComparison.OrdinalIgnoreCase))
            return arguments[i + 1];
    }
    return null;
}

static async Task InitializeAndSeedAsync(IServiceProvider services, bool resetAdmin, string? explicitPassword, Microsoft.Extensions.Logging.ILogger logger)
{
    for (var attempt = 1; attempt <= 10; attempt++)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenServerMonitorDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AppUser>>();
            await PartitionSqlHelper.EnsureSchemaAndPartitionsAsync(db);
            await AdminSeeder.SeedOrResetAdminAsync(db, hasher, resetAdmin, explicitPassword, logger);
            return;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "WebApi database init attempt {Attempt}/10 failed; retrying in 2s...", attempt);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

sealed record LoginRequest(string Email, string Password);
sealed record AcceptInviteRequest(string Token, string DisplayName, string Password);
sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
sealed record UpsertGroupRequest(string Name, string? Description, string? Tag);
sealed record RegisterServerRequest(string Hostname, string? DisplayName, string PublicKey, Guid? GroupId, int? CollectionIntervalSeconds, List<string>? ExcludedDisks, double? CpuAlertThreshold, double? MemoryAlertThreshold, double? DiskAlertThreshold, string? GoogleChatWebhook, string? TeamsWebhook, bool EmailAlertsEnabled, string? EmailRecipients);
sealed record UpdateServerRequest(string? DisplayName, Guid? GroupId, bool ClearGroup, int? CollectionIntervalSeconds, List<string>? ExcludedDisks, double? CpuAlertThreshold, double? MemoryAlertThreshold, double? DiskAlertThreshold, string? GoogleChatWebhook, string? TeamsWebhook, bool? EmailAlertsEnabled, string? EmailRecipients, bool? LogCollectionEnabled, string? MinLogLevel, List<string>? LogChannels);
sealed record RotateKeyRequest(string NewPublicKey);
sealed record UpdateSmtpRequest(string Host, int Port, bool UseTls, string? Username, string? Password, string FromAddress, string? FromName);
sealed record TestSmtpRequest(string ToAddress);
sealed record InviteUserRequest(string Email, string Role);
sealed record UpdateRoleRequest(string Role);
sealed record UpdateUserStatusRequest(bool IsActive);
sealed record TriggerDiskAnalysisRequest(string MountPoint, int? MaxDepth = 4);
sealed record FetchServiceLogsRequest(string ServiceName, int? MaxLines = 100);
