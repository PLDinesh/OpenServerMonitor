using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using OpenServerMonitor.Data.Entities;

namespace OpenServerMonitor.Data;

public sealed class OpenServerMonitorDbContext(DbContextOptions<OpenServerMonitorDbContext> options)
    : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<ServerGroup> ServerGroups => Set<ServerGroup>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<AlertEvent> AlertEvents => Set<AlertEvent>();
    public DbSet<NotificationLog> NotificationLogs => Set<NotificationLog>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<UserInvite> UserInvites => Set<UserInvite>();
    public DbSet<SmtpConfiguration> SmtpConfigurations => Set<SmtpConfiguration>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<AgentSystemInventory> AgentSystemInventories => Set<AgentSystemInventory>();
    public DbSet<AgentDiskHealth> AgentDiskHealths => Set<AgentDiskHealth>();
    public DbSet<AgentDiskAnalysis> AgentDiskAnalyses => Set<AgentDiskAnalysis>();
    public DbSet<AgentServicesSnapshot> AgentServicesSnapshots => Set<AgentServicesSnapshot>();
    public DbSet<AgentServiceLogRequest> AgentServiceLogRequests => Set<AgentServiceLogRequest>();

    public DbSet<CpuMetric> CpuMetrics => Set<CpuMetric>();
    public DbSet<MemoryMetric> MemoryMetrics => Set<MemoryMetric>();
    public DbSet<DiskMetric> DiskMetrics => Set<DiskMetric>();
    public DbSet<ProcessMetric> ProcessMetrics => Set<ProcessMetric>();
    public DbSet<SessionMetric> SessionMetrics => Set<SessionMetric>();
    public DbSet<NetworkMetric> NetworkMetrics => Set<NetworkMetric>();
    public DbSet<SystemLogEntry> SystemLogEntries => Set<SystemLogEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<DataProtectionKey>(e =>
        {
            e.ToTable("data_protection_keys");
        });

        modelBuilder.Entity<ServerGroup>(e =>
        {
            e.ToTable("server_groups");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Description).HasMaxLength(512);
            e.Property(x => x.Tag).HasMaxLength(64);
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<Agent>(e =>
        {
            e.ToTable("agents");
            e.HasKey(x => x.Id);
            e.Property(x => x.Hostname).HasMaxLength(255).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(255).IsRequired();
            e.Property(x => x.PublicKey).HasMaxLength(256).IsRequired();
            e.Property(x => x.PendingPublicKey).HasMaxLength(256);
            e.Property(x => x.OsVersion).HasMaxLength(128);
            e.Property(x => x.Architecture).HasMaxLength(64);
            e.Property(x => x.AgentVersion).HasMaxLength(64);
            e.Property(x => x.ExcludedDisksJson).HasColumnType("text").IsRequired();
            e.Property(x => x.LogChannelsJson).HasColumnType("text").IsRequired();
            e.Property(x => x.AwsInstanceId).HasMaxLength(64);
            e.Property(x => x.AwsRegion).HasMaxLength(64);
            e.Property(x => x.AwsInstanceType).HasMaxLength(64);
            e.Property(x => x.GoogleChatWebhookEncrypted).HasColumnType("text");
            e.Property(x => x.TeamsWebhookEncrypted).HasColumnType("text");
            e.Property(x => x.EmailRecipients).HasMaxLength(1024);
            e.HasOne(x => x.Group)
                .WithMany(g => g.Agents)
                .HasForeignKey(x => x.GroupId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.Hostname);
            e.HasIndex(x => x.Status);
        });

        modelBuilder.Entity<AlertEvent>(e =>
        {
            e.ToTable("alert_events");
            e.HasKey(x => x.Id);
            e.Property(x => x.RuleKey).HasMaxLength(128).IsRequired();
            e.Property(x => x.Title).HasMaxLength(256).IsRequired();
            e.Property(x => x.Message).HasColumnType("text").IsRequired();
            e.HasOne(x => x.Agent)
                .WithMany()
                .HasForeignKey(x => x.AgentId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.AgentId, x.RuleKey, x.IsResolved });
            e.HasIndex(x => x.OccurredAtUtc);
        });

        modelBuilder.Entity<AgentSystemInventory>(e =>
        {
            e.ToTable("agent_system_inventories");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.CpuModel).HasMaxLength(256).IsRequired();
            e.Property(x => x.OsName).HasMaxLength(256).IsRequired();
            e.Property(x => x.OsVersion).HasMaxLength(128).IsRequired();
            e.Property(x => x.KernelVersion).HasMaxLength(128).IsRequired();
            e.Property(x => x.Architecture).HasMaxLength(64).IsRequired();
            e.Property(x => x.PackageManager).HasMaxLength(64).IsRequired();
            e.Property(x => x.InstalledPackagesJson).HasColumnType("text").IsRequired();
            e.Property(x => x.DeployedUpdatesJson).HasColumnType("text").IsRequired();
            e.Property(x => x.PendingUpdatesJson).HasColumnType("text").IsRequired();
            e.HasOne(x => x.Agent)
                .WithOne()
                .HasForeignKey<AgentSystemInventory>(x => x.AgentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentDiskHealth>(e =>
        {
            e.ToTable("agent_disk_health");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.DisksJson).HasColumnType("text").IsRequired();
            e.HasOne(x => x.Agent)
                .WithOne()
                .HasForeignKey<AgentDiskHealth>(x => x.AgentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentDiskAnalysis>(e =>
        {
            e.ToTable("agent_disk_analyses");
            e.HasKey(x => x.Id);
            e.Property(x => x.MountPoint).HasMaxLength(256).IsRequired();
            e.Property(x => x.ErrorMessage).HasMaxLength(1024);
            e.Property(x => x.TreeJson).HasColumnType("text").IsRequired();
            e.Property(x => x.ExtensionsJson).HasColumnType("text").IsRequired();
            e.Property(x => x.LargestFilesJson).HasColumnType("text").IsRequired();
            e.HasIndex(x => new { x.AgentId, x.MountPoint }).IsUnique();
            e.HasOne(x => x.Agent)
                .WithMany()
                .HasForeignKey(x => x.AgentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentServicesSnapshot>(e =>
        {
            e.ToTable("agent_services_snapshots");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.ServicesJson).HasColumnType("text").IsRequired();
            e.Property(x => x.ScheduledTasksJson).HasColumnType("text").IsRequired();
            e.HasOne(x => x.Agent)
                .WithOne()
                .HasForeignKey<AgentServicesSnapshot>(x => x.AgentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentServiceLogRequest>(e =>
        {
            e.ToTable("agent_service_log_requests");
            e.HasKey(x => x.Id);
            e.Property(x => x.ServiceName).HasMaxLength(256).IsRequired();
            e.Property(x => x.Status).HasMaxLength(32).IsRequired();
            e.Property(x => x.ErrorMessage).HasMaxLength(1024);
            e.Property(x => x.LogsJson).HasColumnType("text").IsRequired();
            e.HasIndex(x => new { x.AgentId, x.ServiceName }).IsUnique();
            e.HasOne(x => x.Agent)
                .WithMany()
                .HasForeignKey(x => x.AgentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<NotificationLog>(e =>
        {
            e.ToTable("notification_logs");
            e.HasKey(x => x.Id);
            e.Property(x => x.RuleKey).HasMaxLength(128).IsRequired();
            e.Property(x => x.ExternalThreadKey).HasMaxLength(256);
            e.Property(x => x.ErrorMessage).HasColumnType("text");
            e.HasIndex(x => new { x.AgentId, x.RuleKey, x.Channel, x.SentAtUtc });
        });

        modelBuilder.Entity<AppUser>(e =>
        {
            e.ToTable("app_users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Email).HasMaxLength(256).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(256).IsRequired();
            e.Property(x => x.PasswordHash).HasColumnType("text").IsRequired();
            e.HasIndex(x => x.Email).IsUnique();
        });

        modelBuilder.Entity<UserInvite>(e =>
        {
            e.ToTable("user_invites");
            e.HasKey(x => x.Id);
            e.Property(x => x.Email).HasMaxLength(256).IsRequired();
            e.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
        });

        modelBuilder.Entity<SmtpConfiguration>(e =>
        {
            e.ToTable("smtp_configurations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Host).HasMaxLength(256).IsRequired();
            e.Property(x => x.Username).HasMaxLength(256);
            e.Property(x => x.PasswordEncrypted).HasColumnType("text");
            e.Property(x => x.FromAddress).HasMaxLength(256).IsRequired();
            e.Property(x => x.FromName).HasMaxLength(256).IsRequired();
        });

        modelBuilder.Entity<AuditLog>(e =>
        {
            e.ToTable("audit_logs");
            e.HasKey(x => x.Id);
            e.Property(x => x.UserEmail).HasMaxLength(256).IsRequired();
            e.Property(x => x.Action).HasMaxLength(128).IsRequired();
            e.Property(x => x.TargetType).HasMaxLength(128).IsRequired();
            e.Property(x => x.TargetId).HasMaxLength(128);
            e.Property(x => x.Details).HasColumnType("text");
            e.HasIndex(x => x.OccurredAtUtc);
        });

        modelBuilder.Entity<AgentSystemInventory>(e =>
        {
            e.ToTable("agent_system_inventories");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.CpuModel).HasMaxLength(256).IsRequired();
            e.Property(x => x.OsName).HasMaxLength(256).IsRequired();
            e.Property(x => x.OsVersion).HasMaxLength(128).IsRequired();
            e.Property(x => x.KernelVersion).HasMaxLength(128).IsRequired();
            e.Property(x => x.Architecture).HasMaxLength(64).IsRequired();
            e.Property(x => x.PackageManager).HasMaxLength(64).IsRequired();
            e.Property(x => x.InstalledPackagesJson).HasColumnType("text").IsRequired();
            e.Property(x => x.DeployedUpdatesJson).HasColumnType("text").IsRequired();
            e.Property(x => x.PendingUpdatesJson).HasColumnType("text").IsRequired();
            e.HasOne(x => x.Agent)
                .WithOne()
                .HasForeignKey<AgentSystemInventory>(x => x.AgentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentDiskHealth>(e =>
        {
            e.ToTable("agent_disk_health");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.DisksJson).HasColumnType("text").IsRequired();
            e.HasOne(x => x.Agent)
                .WithOne()
                .HasForeignKey<AgentDiskHealth>(x => x.AgentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentDiskAnalysis>(e =>
        {
            e.ToTable("agent_disk_analyses");
            e.HasKey(x => x.Id);
            e.Property(x => x.MountPoint).HasMaxLength(256).IsRequired();
            e.Property(x => x.ErrorMessage).HasMaxLength(1024);
            e.Property(x => x.TreeJson).HasColumnType("text").IsRequired();
            e.Property(x => x.ExtensionsJson).HasColumnType("text").IsRequired();
            e.Property(x => x.LargestFilesJson).HasColumnType("text").IsRequired();
            e.HasIndex(x => new { x.AgentId, x.MountPoint }).IsUnique();
            e.HasOne(x => x.Agent)
                .WithMany()
                .HasForeignKey(x => x.AgentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentServicesSnapshot>(e =>
        {
            e.ToTable("agent_services_snapshots");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.ServicesJson).HasColumnType("text").IsRequired();
            e.Property(x => x.ScheduledTasksJson).HasColumnType("text").IsRequired();
            e.HasOne(x => x.Agent)
                .WithOne()
                .HasForeignKey<AgentServicesSnapshot>(x => x.AgentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentServiceLogRequest>(e =>
        {
            e.ToTable("agent_service_log_requests");
            e.HasKey(x => x.Id);
            e.Property(x => x.ServiceName).HasMaxLength(256).IsRequired();
            e.Property(x => x.Status).HasMaxLength(32).IsRequired();
            e.Property(x => x.ErrorMessage).HasMaxLength(1024);
            e.Property(x => x.LogsJson).HasColumnType("text").IsRequired();
            e.HasIndex(x => new { x.AgentId, x.ServiceName }).IsUnique();
            e.HasOne(x => x.Agent)
                .WithMany()
                .HasForeignKey(x => x.AgentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Time-series metric tables (composite PKs include recorded_at_utc for PostgreSQL range partitioning)
        modelBuilder.Entity<CpuMetric>(e =>
        {
            e.ToTable("cpu_metrics");
            e.HasKey(x => new { x.Id, x.RecordedAtUtc });
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            e.Property(x => x.AgentId).HasColumnName("agent_id");
            e.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc");
            e.Property(x => x.TotalPercent).HasColumnName("total_percent");
            e.Property(x => x.UserPercent).HasColumnName("user_percent");
            e.Property(x => x.SystemPercent).HasColumnName("system_percent");
            e.Property(x => x.IoWaitPercent).HasColumnName("io_wait_percent");
            e.Property(x => x.IdlePercent).HasColumnName("idle_percent");
            e.Property(x => x.PerCorePercentJson).HasColumnName("per_core_percent_json");
            e.Property(x => x.LoadAverage1m).HasColumnName("load_average_1m");
            e.Property(x => x.LoadAverage5m).HasColumnName("load_average_5m");
            e.Property(x => x.LoadAverage15m).HasColumnName("load_average_15m");
            e.Property(x => x.CoreCount).HasColumnName("core_count");
            e.HasIndex(x => new { x.AgentId, x.RecordedAtUtc });
        });

        modelBuilder.Entity<MemoryMetric>(e =>
        {
            e.ToTable("memory_metrics");
            e.HasKey(x => new { x.Id, x.RecordedAtUtc });
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            e.Property(x => x.AgentId).HasColumnName("agent_id");
            e.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc");
            e.Property(x => x.TotalBytes).HasColumnName("total_bytes");
            e.Property(x => x.UsedBytes).HasColumnName("used_bytes");
            e.Property(x => x.AvailableBytes).HasColumnName("available_bytes");
            e.Property(x => x.CachedBytes).HasColumnName("cached_bytes");
            e.Property(x => x.BuffersBytes).HasColumnName("buffers_bytes");
            e.Property(x => x.UsedPercent).HasColumnName("used_percent");
            e.Property(x => x.SwapTotalBytes).HasColumnName("swap_total_bytes");
            e.Property(x => x.SwapUsedBytes).HasColumnName("swap_used_bytes");
            e.Property(x => x.SwapUsedPercent).HasColumnName("swap_used_percent");
            e.HasIndex(x => new { x.AgentId, x.RecordedAtUtc });
        });

        modelBuilder.Entity<DiskMetric>(e =>
        {
            e.ToTable("disk_metrics");
            e.HasKey(x => new { x.Id, x.RecordedAtUtc });
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            e.Property(x => x.AgentId).HasColumnName("agent_id");
            e.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc");
            e.Property(x => x.MountPoint).HasColumnName("mount_point").HasMaxLength(256);
            e.Property(x => x.Filesystem).HasColumnName("filesystem").HasMaxLength(128);
            e.Property(x => x.TotalBytes).HasColumnName("total_bytes");
            e.Property(x => x.UsedBytes).HasColumnName("used_bytes");
            e.Property(x => x.FreeBytes).HasColumnName("free_bytes");
            e.Property(x => x.UsedPercent).HasColumnName("used_percent");
            e.Property(x => x.ReadIops).HasColumnName("read_iops");
            e.Property(x => x.WriteIops).HasColumnName("write_iops");
            e.Property(x => x.ReadBytesPerSec).HasColumnName("read_bytes_per_sec");
            e.Property(x => x.WriteBytesPerSec).HasColumnName("write_bytes_per_sec");
            e.HasIndex(x => new { x.AgentId, x.RecordedAtUtc });
        });

        modelBuilder.Entity<ProcessMetric>(e =>
        {
            e.ToTable("process_metrics");
            e.HasKey(x => new { x.Id, x.RecordedAtUtc });
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            e.Property(x => x.AgentId).HasColumnName("agent_id");
            e.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc");
            e.Property(x => x.Pid).HasColumnName("pid");
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(256);
            e.Property(x => x.Username).HasColumnName("username").HasMaxLength(128);
            e.Property(x => x.State).HasColumnName("state").HasMaxLength(64);
            e.Property(x => x.CpuPercent).HasColumnName("cpu_percent");
            e.Property(x => x.WorkingSetBytes).HasColumnName("working_set_bytes");
            e.Property(x => x.PrivateBytes).HasColumnName("private_bytes");
            e.Property(x => x.CommandLine).HasColumnName("command_line").HasMaxLength(512);
            e.Property(x => x.ThreadCount).HasColumnName("thread_count");
            e.HasIndex(x => new { x.AgentId, x.RecordedAtUtc });
        });

        modelBuilder.Entity<SessionMetric>(e =>
        {
            e.ToTable("session_metrics");
            e.HasKey(x => new { x.Id, x.RecordedAtUtc });
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            e.Property(x => x.AgentId).HasColumnName("agent_id");
            e.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc");
            e.Property(x => x.SessionId).HasColumnName("session_id").HasMaxLength(128);
            e.Property(x => x.Username).HasColumnName("username").HasMaxLength(128);
            e.Property(x => x.SessionType).HasColumnName("session_type").HasMaxLength(64);
            e.Property(x => x.ClientHost).HasColumnName("client_host").HasMaxLength(256);
            e.Property(x => x.State).HasColumnName("state").HasMaxLength(64);
            e.Property(x => x.LogonTimeUtc).HasColumnName("logon_time_utc");
            e.HasIndex(x => new { x.AgentId, x.RecordedAtUtc });
        });

        modelBuilder.Entity<NetworkMetric>(e =>
        {
            e.ToTable("network_metrics");
            e.HasKey(x => new { x.Id, x.RecordedAtUtc });
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            e.Property(x => x.AgentId).HasColumnName("agent_id");
            e.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc");
            e.Property(x => x.InterfaceName).HasColumnName("interface_name").HasMaxLength(128);
            e.Property(x => x.MacAddress).HasColumnName("mac_address").HasMaxLength(64);
            e.Property(x => x.Ipv4Addresses).HasColumnName("ipv4_addresses").HasMaxLength(512);
            e.Property(x => x.Ipv6Addresses).HasColumnName("ipv6_addresses").HasMaxLength(512);
            e.Property(x => x.LinkSpeedMbps).HasColumnName("link_speed_mbps");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(64);
            e.Property(x => x.RxBytesPerSec).HasColumnName("rx_bytes_per_sec");
            e.Property(x => x.TxBytesPerSec).HasColumnName("tx_bytes_per_sec");
            e.Property(x => x.RxPacketsPerSec).HasColumnName("rx_packets_per_sec");
            e.Property(x => x.TxPacketsPerSec).HasColumnName("tx_packets_per_sec");
            e.Property(x => x.RxErrors).HasColumnName("rx_errors");
            e.Property(x => x.TxErrors).HasColumnName("tx_errors");
            e.Property(x => x.RxDrops).HasColumnName("rx_drops");
            e.Property(x => x.TxDrops).HasColumnName("tx_drops");
            e.HasIndex(x => new { x.AgentId, x.RecordedAtUtc });
        });

        modelBuilder.Entity<SystemLogEntry>(e =>
        {
            e.ToTable("system_log_entries");
            e.HasKey(x => new { x.Id, x.RecordedAtUtc });
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            e.Property(x => x.AgentId).HasColumnName("agent_id");
            e.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc");
            e.Property(x => x.Channel).HasColumnName("channel").HasMaxLength(128);
            e.Property(x => x.Source).HasColumnName("source").HasMaxLength(256);
            e.Property(x => x.EventId).HasColumnName("event_id");
            e.Property(x => x.Level).HasColumnName("level");
            e.Property(x => x.Message).HasColumnName("message").HasColumnType("text");
            e.HasIndex(x => new { x.AgentId, x.RecordedAtUtc });
        });
    }
}
