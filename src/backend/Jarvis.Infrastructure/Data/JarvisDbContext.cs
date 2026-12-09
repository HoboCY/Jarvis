using Jarvis.Domain.Actions;
using Jarvis.Domain.Attachments;
using Jarvis.Domain.Conversations;
using Jarvis.Domain.Approvals;
using Jarvis.Domain.Devices;
using Jarvis.Domain.Email;
using Jarvis.Domain.Idempotency;
using Jarvis.Domain.Identity;
using Jarvis.Domain.Knowledge;
using Jarvis.Domain.Outbox;
using Jarvis.Domain.Notifications;
using Jarvis.Domain.Memory;
using Jarvis.Domain.Tasks;
using Jarvis.Domain.Mobile;
using Jarvis.Domain.Mcp;
using Jarvis.Domain.Reminders;
using Jarvis.Domain.Routines;
using Jarvis.Domain.Skills;
using Jarvis.Domain.Workspaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Jarvis.Infrastructure.Data;

public sealed class JarvisDbContext(DbContextOptions<JarvisDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Device> Devices => Set<Device>();

    public DbSet<Conversation> Conversations => Set<Conversation>();

    public DbSet<Message> Messages => Set<Message>();

    public DbSet<RealtimeSession> RealtimeSessions => Set<RealtimeSession>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<Jarvis.Domain.Tasks.Task> Tasks => Set<Jarvis.Domain.Tasks.Task>();

    public DbSet<TaskEvent> TaskEvents => Set<TaskEvent>();

    public DbSet<TaskExecution> TaskExecutions => Set<TaskExecution>();

    public DbSet<TaskUserInputRequest> TaskUserInputRequests => Set<TaskUserInputRequest>();

    public DbSet<Approval> Approvals => Set<Approval>();

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<ConversationSummary> ConversationSummaries => Set<ConversationSummary>();

    public DbSet<MemoryFact> MemoryFacts => Set<MemoryFact>();

    public DbSet<MobilePairing> MobilePairings => Set<MobilePairing>();

    public DbSet<MobileSession> MobileSessions => Set<MobileSession>();

    public DbSet<EmailConnection> EmailConnections => Set<EmailConnection>();

    public DbSet<EmailMonitorSetting> EmailMonitorSettings => Set<EmailMonitorSetting>();

    public DbSet<EmailMonitorSeenMessage> EmailMonitorSeenMessages => Set<EmailMonitorSeenMessage>();

    public DbSet<Reminder> Reminders => Set<Reminder>();

    public DbSet<McpServerConfig> McpServers => Set<McpServerConfig>();

    public DbSet<ExternalActionProposal> ExternalActionProposals => Set<ExternalActionProposal>();

    public DbSet<ScheduledRoutine> ScheduledRoutines => Set<ScheduledRoutine>();

    public DbSet<Attachment> Attachments => Set<Attachment>();

    public DbSet<ProjectProfile> ProjectProfiles => Set<ProjectProfile>();

    public DbSet<AgentSkill> AgentSkills => Set<AgentSkill>();

    public DbSet<UserSecret> UserSecrets => Set<UserSecret>();

    public DbSet<KnowledgeDocument> KnowledgeDocuments => Set<KnowledgeDocument>();

    public DbSet<KnowledgeChunk> KnowledgeChunks => Set<KnowledgeChunk>();

    public DbSet<KnowledgeFolderSource> KnowledgeFolderSources => Set<KnowledgeFolderSource>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users");
            entity.HasKey(user => user.Id);
            entity.Property(user => user.DisplayName).HasMaxLength(200).IsRequired();
            entity.Property(user => user.Locale).HasMaxLength(32).IsRequired();
            entity.Property(user => user.TimeZone).HasMaxLength(128).IsRequired();
            ConfigureVersion(entity.Property(user => user.Version));
        });

        modelBuilder.Entity<Device>(entity =>
        {
            entity.ToTable("Devices");
            entity.HasKey(device => device.Id);
            entity.Property(device => device.Name).HasMaxLength(200).IsRequired();
            entity.Property(device => device.Platform).HasMaxLength(64).IsRequired();
            entity.Property(device => device.CapabilitiesJson).IsRequired();
            entity.Property(device => device.AllowedRootsJson).IsRequired();
            entity.Property(device => device.CredentialHash).HasMaxLength(256);
            entity.HasIndex(device => new { device.UserId, device.Name }).IsUnique();
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(device => device.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(device => device.Version));
        });

        modelBuilder.Entity<Conversation>(entity =>
        {
            entity.ToTable("Conversations");
            entity.HasKey(conversation => conversation.Id);
            entity.Property(conversation => conversation.Title).HasMaxLength(500).IsRequired();
            entity.HasIndex(conversation => new { conversation.UserId, conversation.LastActivityAtMs });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(conversation => conversation.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ConversationSummary>()
                .WithMany()
                .HasForeignKey(conversation => conversation.CurrentSummaryId)
                .OnDelete(DeleteBehavior.SetNull);
            ConfigureVersion(entity.Property(conversation => conversation.Version));
        });

        modelBuilder.Entity<ConversationSummary>(entity =>
        {
            entity.ToTable("ConversationSummaries");
            entity.HasKey(summary => summary.Id);
            entity.Property(summary => summary.Summary).HasMaxLength(200_000).IsRequired();
            entity.Property(summary => summary.Model).HasMaxLength(200).IsRequired();
            entity.HasIndex(summary => new { summary.ConversationId, summary.ToSequence });
            entity.HasOne<Conversation>()
                .WithMany()
                .HasForeignKey(summary => summary.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(summary => summary.Version));
        });

        modelBuilder.Entity<MemoryFact>(entity =>
        {
            entity.ToTable("MemoryFacts");
            entity.HasKey(fact => fact.Id);
            entity.Property(fact => fact.Key).HasMaxLength(200).IsRequired();
            entity.Property(fact => fact.ValueJson).HasMaxLength(100_000).IsRequired();
            entity.Property(fact => fact.Confidence).IsRequired();
            entity.Property(fact => fact.EmbeddingModel).HasMaxLength(128);
            entity.HasIndex(fact => new { fact.UserId, fact.Key })
                .HasFilter("Status = 0")
                .IsUnique();
            entity.HasIndex(fact => new { fact.UserId, fact.Status, fact.UpdatedAtMs });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(fact => fact.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Message>()
                .WithMany()
                .HasForeignKey(fact => fact.SourceMessageId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<MemoryFact>()
                .WithMany()
                .HasForeignKey(fact => fact.SupersedesMemoryId)
                .OnDelete(DeleteBehavior.Restrict);
            ConfigureVersion(entity.Property(fact => fact.Version));
        });

        modelBuilder.Entity<Message>(entity =>
        {
            entity.ToTable("Messages");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Text).HasMaxLength(100_000);
            entity.Property(message => message.ClientRequestId).HasMaxLength(200);
            entity.Property(message => message.MetadataJson).IsRequired();
            entity.HasIndex(message => new { message.ConversationId, message.Sequence }).IsUnique();
            entity.HasIndex(message => new { message.ConversationId, message.ExternalItemId }).IsUnique();
            entity.HasIndex(message => new { message.ConversationId, message.ClientRequestId }).IsUnique();
            entity.HasOne<Conversation>()
                .WithMany()
                .HasForeignKey(message => message.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(message => message.Version));
        });

        modelBuilder.Entity<RealtimeSession>(entity =>
        {
            entity.ToTable("RealtimeSessions");
            entity.HasKey(session => session.Id);
            entity.Property(session => session.Model).HasMaxLength(200).IsRequired();
            entity.Property(session => session.Voice).HasMaxLength(100).IsRequired();
            entity.Property(session => session.ExternalSessionId).HasMaxLength(200);
            entity.Property(session => session.EndReason).HasMaxLength(500);
            entity.HasIndex(session => new { session.ConversationId, session.StartedAtMs });
            entity.HasIndex(session => session.ExternalSessionId).IsUnique();
            entity.HasOne<Conversation>()
                .WithMany()
                .HasForeignKey(session => session.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Device>()
                .WithMany()
                .HasForeignKey(session => session.DeviceId)
                .OnDelete(DeleteBehavior.Restrict);
            ConfigureVersion(entity.Property(session => session.Version));
        });

        modelBuilder.Entity<IdempotencyRecord>(entity =>
        {
            entity.ToTable("IdempotencyRecords");
            entity.HasKey(record => new { record.UserId, record.Scope, record.IdempotencyKey });
            entity.Property(record => record.Scope).HasMaxLength(200);
            entity.Property(record => record.IdempotencyKey).HasMaxLength(200);
            entity.Property(record => record.RequestHash).HasMaxLength(128).IsRequired();
            entity.Property(record => record.ResponseJson).IsRequired();
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(record => record.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(record => record.Version));
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("OutboxMessages");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.EventType).HasMaxLength(200).IsRequired();
            entity.Property(message => message.PayloadJson).IsRequired();
            entity.Property(message => message.LastError).HasMaxLength(2_000);
            entity.HasIndex(message => new
            {
                message.PublishedAtMs,
                message.NextAttemptAtMs,
                message.ClaimedUntilMs
            });
            ConfigureVersion(entity.Property(message => message.Version));
        });

        modelBuilder.Entity<Jarvis.Domain.Tasks.Task>(entity =>
        {
            entity.ToTable("Tasks");
            entity.HasKey(task => task.Id);
            entity.Property(task => task.Goal).HasMaxLength(100_000).IsRequired();
            entity.Property(task => task.ExpectedOutput).HasMaxLength(100_000);
            entity.Property(task => task.RequiredCapabilitiesJson).IsRequired();
            entity.Property(task => task.AttachmentRefsJson).HasMaxLength(200_000).IsRequired();
            entity.Property(task => task.CapabilityEnvelopeJson).HasMaxLength(100_000).HasDefaultValue("{}").IsRequired();
            entity.Property(task => task.LeaseOwner).HasMaxLength(200);
            entity.Property(task => task.ProgressSummary).HasMaxLength(2_000);
            entity.Property(task => task.ResultSummary).HasMaxLength(100_000);
            entity.Property(task => task.ResultPayloadJson).HasMaxLength(1_000_000);
            entity.Property(task => task.ErrorCode).HasMaxLength(200);
            entity.Property(task => task.ErrorMessage).HasMaxLength(4_000);
            entity.HasIndex(task => new { task.UserId, task.Status, task.CreatedAtMs });
            entity.HasIndex(task => new { task.ConversationId, task.Status, task.CreatedAtMs });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(task => task.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Conversation>()
                .WithMany()
                .HasForeignKey(task => task.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Device>()
                .WithMany()
                .HasForeignKey(task => task.PreferredDeviceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Device>()
                .WithMany()
                .HasForeignKey(task => task.AssignedDeviceId)
                .OnDelete(DeleteBehavior.Restrict);
            ConfigureVersion(entity.Property(task => task.Version));
        });

        modelBuilder.Entity<TaskEvent>(entity =>
        {
            entity.ToTable("TaskEvents");
            entity.HasKey(taskEvent => taskEvent.Id);
            entity.Property(taskEvent => taskEvent.EventType).HasMaxLength(200).IsRequired();
            entity.Property(taskEvent => taskEvent.PayloadJson).IsRequired();
            entity.Property(taskEvent => taskEvent.ClientEventId).HasMaxLength(200);
            entity.HasIndex(taskEvent => new { taskEvent.TaskId, taskEvent.Sequence }).IsUnique();
            entity.HasIndex(taskEvent => new { taskEvent.TaskId, taskEvent.DeviceId, taskEvent.ClientEventId }).IsUnique();
            entity.HasOne<Jarvis.Domain.Tasks.Task>()
                .WithMany()
                .HasForeignKey(taskEvent => taskEvent.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(taskEvent => taskEvent.Version));
        });

        modelBuilder.Entity<TaskExecution>(entity =>
        {
            entity.ToTable("TaskExecutions");
            entity.HasKey(execution => execution.Id);
            entity.Property(execution => execution.ExternalExecutionId).HasMaxLength(500);
            entity.Property(execution => execution.CodexThreadId).HasMaxLength(500);
            entity.Property(execution => execution.CodexTurnId).HasMaxLength(500);
            entity.Property(execution => execution.MetadataJson).HasMaxLength(100_000).IsRequired();
            entity.Property(execution => execution.ResultPayloadJson).HasMaxLength(1_000_000);
            entity.Property(execution => execution.ArtifactManifestJson).HasMaxLength(1_000_000).IsRequired();
            entity.HasIndex(execution => new { execution.TaskId, execution.Status });
            entity.HasIndex(execution => execution.TaskId).IsUnique(false);
            entity.HasOne<Jarvis.Domain.Tasks.Task>()
                .WithMany()
                .HasForeignKey(execution => execution.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Device>()
                .WithMany()
                .HasForeignKey(execution => execution.DeviceId)
                .OnDelete(DeleteBehavior.Restrict);
            ConfigureVersion(entity.Property(execution => execution.Version));
        });

        modelBuilder.Entity<TaskUserInputRequest>(entity =>
        {
            entity.ToTable("TaskUserInputRequests");
            entity.HasKey(request => request.Id);
            entity.Property(request => request.RequestId).HasMaxLength(200).IsRequired();
            entity.Property(request => request.RequestIdIsString).IsRequired();
            entity.Property(request => request.ItemId).HasMaxLength(500).IsRequired();
            entity.Property(request => request.ThreadId).HasMaxLength(500).IsRequired();
            entity.Property(request => request.TurnId).HasMaxLength(500).IsRequired();
            entity.Property(request => request.QuestionsJson).HasMaxLength(100_000).IsRequired();
            entity.Property(request => request.AnswersJson).HasMaxLength(100_000);
            entity.HasIndex(request => new { request.DeviceId, request.ExecutionId, request.RequestIdIsString, request.RequestId }).IsUnique();
            entity.HasIndex(request => new { request.TaskId, request.Status, request.CreatedAtMs });
            entity.HasOne<Jarvis.Domain.Tasks.Task>()
                .WithMany()
                .HasForeignKey(request => request.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<TaskExecution>()
                .WithMany()
                .HasForeignKey(request => request.ExecutionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Device>()
                .WithMany()
                .HasForeignKey(request => request.DeviceId)
                .OnDelete(DeleteBehavior.Restrict);
            ConfigureVersion(entity.Property(request => request.Version));
        });

        modelBuilder.Entity<Approval>(entity =>
        {
            entity.ToTable("Approvals");
            entity.HasKey(approval => approval.Id);
            entity.Property(approval => approval.Reason).HasMaxLength(4_000).IsRequired();
            entity.Property(approval => approval.RequestedActionJson).HasMaxLength(1_000_000).IsRequired();
            entity.Property(approval => approval.RequestId).HasMaxLength(200);
            entity.HasIndex(approval => new { approval.TaskId, approval.Status, approval.CreatedAtMs });
            entity.HasIndex(approval => new { approval.DeviceId, approval.ExecutionId, approval.RequestId }).IsUnique();
            entity.HasOne<Jarvis.Domain.Tasks.Task>()
                .WithMany()
                .HasForeignKey(approval => approval.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<TaskExecution>()
                .WithMany()
                .HasForeignKey(approval => approval.ExecutionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Device>()
                .WithMany()
                .HasForeignKey(approval => approval.DeviceId)
                .OnDelete(DeleteBehavior.Restrict);
            ConfigureVersion(entity.Property(approval => approval.Version));
        });

        modelBuilder.Entity<Notification>(entity =>
        {
            entity.ToTable("Notifications");
            entity.HasKey(notification => notification.Id);
            entity.Property(notification => notification.Type).HasMaxLength(200).IsRequired();
            entity.Property(notification => notification.Title).HasMaxLength(500).IsRequired();
            entity.Property(notification => notification.Body).HasMaxLength(100_000).IsRequired();
            entity.Property(notification => notification.ActionsJson).IsRequired();
            entity.Property(notification => notification.DedupKey).HasMaxLength(500).IsRequired();
            entity.HasIndex(notification => new { notification.UserId, notification.DedupKey }).IsUnique();
            entity.HasIndex(notification => new { notification.UserId, notification.Status, notification.CreatedAtMs });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(notification => notification.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Conversation>()
                .WithMany()
                .HasForeignKey(notification => notification.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Jarvis.Domain.Tasks.Task>()
                .WithMany()
                .HasForeignKey(notification => notification.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Approval>()
                .WithMany()
                .HasForeignKey(notification => notification.ApprovalId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(notification => notification.Version));
        });

        modelBuilder.Entity<MobilePairing>(entity =>
        {
            entity.ToTable("MobilePairings");
            entity.HasKey(pairing => pairing.Id);
            entity.Property(pairing => pairing.CodeHash).HasMaxLength(128).IsRequired();
            entity.Property(pairing => pairing.DeviceName).HasMaxLength(200).IsRequired();
            entity.Property(pairing => pairing.Platform).HasMaxLength(64).IsRequired();
            entity.Property(pairing => pairing.CapabilitiesJson).HasMaxLength(20_000).IsRequired();
            entity.HasIndex(pairing => pairing.CodeHash).IsUnique();
            entity.HasIndex(pairing => new { pairing.UserId, pairing.ExpiresAtMs, pairing.ConsumedAtMs });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(pairing => pairing.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(pairing => pairing.Version));
        });

        modelBuilder.Entity<MobileSession>(entity =>
        {
            entity.ToTable("MobileSessions");
            entity.HasKey(session => session.Id);
            entity.Property(session => session.RefreshTokenHash).HasMaxLength(128).IsRequired();
            entity.HasIndex(session => session.RefreshTokenHash).IsUnique();
            entity.HasIndex(session => new { session.UserId, session.DeviceId, session.RevokedAtMs });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(session => session.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Device>()
                .WithMany()
                .HasForeignKey(session => session.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(session => session.Version));
        });

        modelBuilder.Entity<EmailConnection>(entity =>
        {
            entity.ToTable("EmailConnections");
            entity.HasKey(connection => connection.Id);
            entity.Property(connection => connection.Provider).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(connection => connection.DisplayAddress).HasMaxLength(320).IsRequired();
            entity.Property(connection => connection.ProtectedRefreshToken).HasMaxLength(16_384).IsRequired();
            entity.Property(connection => connection.Scopes).HasMaxLength(1_000).IsRequired();
            entity.Property(connection => connection.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.HasIndex(connection => new { connection.UserId, connection.Provider }).IsUnique();
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(connection => connection.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(connection => connection.Version));
        });

        modelBuilder.Entity<EmailMonitorSetting>(entity =>
        {
            entity.ToTable("EmailMonitorSettings");
            entity.HasKey(setting => setting.UserId);
            entity.Property(setting => setting.AutoMarkReadOnList).HasDefaultValue(true);
            entity.Property(setting => setting.VipSendersJson).HasMaxLength(20_000).IsRequired();
            entity.Property(setting => setting.ImportantKeywordsJson).HasMaxLength(20_000).IsRequired();
            entity.Property(setting => setting.LastSummary).HasMaxLength(500);
            entity.Property(setting => setting.LastError).HasMaxLength(500);
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(setting => setting.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(setting => setting.Version));
        });

        modelBuilder.Entity<EmailMonitorSeenMessage>(entity =>
        {
            entity.ToTable("EmailMonitorSeenMessages");
            entity.HasKey(seen => seen.Id);
            entity.Property(seen => seen.Provider).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(seen => seen.ExternalMessageId).HasMaxLength(256).IsRequired();
            entity.Property(seen => seen.ImportanceLevel).HasMaxLength(32).IsRequired();
            entity.Property(seen => seen.Reason).HasMaxLength(500);
            entity.HasIndex(seen => new { seen.UserId, seen.Provider, seen.ExternalMessageId }).IsUnique();
            entity.HasIndex(seen => new { seen.UserId, seen.FirstSeenAtMs });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(seen => seen.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Reminder>(entity =>
        {
            entity.ToTable("Reminders");
            entity.HasKey(reminder => reminder.Id);
            entity.Property(reminder => reminder.Title).HasMaxLength(200).IsRequired();
            entity.Property(reminder => reminder.Detail).HasMaxLength(2000);
            entity.Property(reminder => reminder.SourceKind).HasMaxLength(32).IsRequired();
            entity.Property(reminder => reminder.SourceRef).HasMaxLength(256);
            entity.Property(reminder => reminder.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(reminder => reminder.LastReminderStage).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.HasIndex(reminder => new { reminder.UserId, reminder.Status, reminder.DueAtMs });
            entity.HasIndex(reminder => new { reminder.UserId, reminder.SourceRef })
                .IsUnique()
                .HasFilter("\"SourceRef\" IS NOT NULL");
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(reminder => reminder.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(reminder => reminder.Version));
        });

        modelBuilder.Entity<McpServerConfig>(entity =>
        {
            entity.ToTable("McpServers");
            entity.HasKey(server => server.Id);
            entity.Property(server => server.Name).HasMaxLength(64).IsRequired();
            entity.Property(server => server.Transport).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(server => server.Command).HasMaxLength(500);
            entity.Property(server => server.ArgsJson).HasMaxLength(20_000).IsRequired();
            entity.Property(server => server.ProtectedEnvJson).HasMaxLength(64_000);
            entity.Property(server => server.EndpointUrl).HasMaxLength(1_000);
            entity.Property(server => server.ProtectedHeadersJson).HasMaxLength(64_000);
            entity.Property(server => server.ToolPolicy).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.HasIndex(server => new { server.UserId, server.Name }).IsUnique();
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(server => server.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(server => server.Version));
        });

        modelBuilder.Entity<ExternalActionProposal>(entity =>
        {
            entity.ToTable("ExternalActionProposals");
            entity.HasKey(proposal => proposal.Id);
            entity.Property(proposal => proposal.ActionKind).HasMaxLength(64).IsRequired();
            entity.Property(proposal => proposal.Provider).HasMaxLength(32).IsRequired();
            entity.Property(proposal => proposal.Summary).HasMaxLength(500).IsRequired();
            entity.Property(proposal => proposal.PayloadJson).HasMaxLength(64_000).IsRequired();
            entity.Property(proposal => proposal.CreatedByTurnKey).HasMaxLength(200);
            entity.Property(proposal => proposal.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(proposal => proposal.ResultSummary).HasMaxLength(2_000);
            entity.Property(proposal => proposal.ErrorMessage).HasMaxLength(2_000);
            entity.HasIndex(proposal => new { proposal.UserId, proposal.Status, proposal.CreatedAtMs });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(proposal => proposal.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(proposal => proposal.Version));
        });

        modelBuilder.Entity<ScheduledRoutine>(entity =>
        {
            entity.ToTable("ScheduledRoutines");
            entity.HasKey(routine => routine.Id);
            entity.Property(routine => routine.Name).HasMaxLength(100).IsRequired();
            entity.Property(routine => routine.ActionKind).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(routine => routine.Prompt).HasMaxLength(4_000);
            entity.Property(routine => routine.SkillArgumentsJson).HasMaxLength(8_000);
            entity.Property(routine => routine.ScheduleKind).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(routine => routine.TimeZoneId).HasMaxLength(64).IsRequired();
            entity.Property(routine => routine.LastSummary).HasMaxLength(2_000);
            entity.Property(routine => routine.LastError).HasMaxLength(500);
            entity.HasIndex(routine => new { routine.UserId, routine.Name }).IsUnique();
            entity.HasIndex(routine => new { routine.Enabled, routine.NextRunAtMs });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(routine => routine.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(routine => routine.Version));
        });

        modelBuilder.Entity<Attachment>(entity =>
        {
            entity.ToTable("Attachments");
            entity.HasKey(att => att.Id);
            entity.Property(att => att.FileName).HasMaxLength(256).IsRequired();
            entity.Property(att => att.ContentType).HasMaxLength(128).IsRequired();
            entity.Property(att => att.Sha256).HasMaxLength(64).IsRequired();
            entity.Property(att => att.StoragePath).HasMaxLength(1_000).IsRequired();
            entity.Property(att => att.ExtractedText).HasMaxLength(64_000);
            entity.HasIndex(att => new { att.UserId, att.ConversationId, att.CreatedAtMs });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(att => att.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(att => att.Version));
        });

        modelBuilder.Entity<ProjectProfile>(entity =>
        {
            entity.ToTable("ProjectProfiles");
            entity.HasKey(profile => profile.Id);
            entity.Property(profile => profile.Name).HasMaxLength(64).IsRequired();
            entity.Property(profile => profile.RootPath).HasMaxLength(1_000).IsRequired();
            entity.Property(profile => profile.Description).HasMaxLength(500);
            entity.HasIndex(profile => new { profile.UserId, profile.Name }).IsUnique();
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(profile => profile.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(profile => profile.Version));
        });

        modelBuilder.Entity<AgentSkill>(entity =>
        {
            entity.ToTable("AgentSkills");
            entity.HasKey(skill => skill.Id);
            entity.Property(skill => skill.Slug).HasMaxLength(64).IsRequired();
            entity.Property(skill => skill.Title).HasMaxLength(120).IsRequired();
            entity.Property(skill => skill.Description).HasMaxLength(400).IsRequired();
            entity.Property(skill => skill.InstructionsMarkdown).HasMaxLength(32_000).IsRequired();
            entity.Property(skill => skill.ScriptContent).HasMaxLength(65_536);
            entity.Property(skill => skill.RequiredSecretsJson).HasMaxLength(4_000).IsRequired();
            entity.Property(skill => skill.LastRunSummary).HasMaxLength(2_000);
            entity.Property(skill => skill.LastRunError).HasMaxLength(1_000);
            entity.HasIndex(skill => new { skill.UserId, skill.Slug }).IsUnique();
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(skill => skill.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(skill => skill.Version));
        });

        modelBuilder.Entity<UserSecret>(entity =>
        {
            entity.ToTable("UserSecrets");
            entity.HasKey(secret => secret.Id);
            entity.Property(secret => secret.Name).HasMaxLength(64).IsRequired();
            entity.Property(secret => secret.ProtectedValue).HasMaxLength(32_000).IsRequired();
            entity.Property(secret => secret.Description).HasMaxLength(200);
            entity.HasIndex(secret => new { secret.UserId, secret.Name }).IsUnique();
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(secret => secret.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(secret => secret.Version));
        });

        modelBuilder.Entity<KnowledgeFolderSource>(entity =>
        {
            entity.ToTable("KnowledgeFolderSources");
            entity.HasKey(source => source.Id);
            entity.Property(source => source.Name).HasMaxLength(100).IsRequired();
            entity.Property(source => source.RootPath).HasMaxLength(1_000).IsRequired();
            entity.Property(source => source.IncludeExtensionsJson).HasMaxLength(4_000).IsRequired();
            entity.Property(source => source.LastSyncSummary).HasMaxLength(500);
            entity.Property(source => source.LastSyncError).HasMaxLength(1_000);
            entity.HasIndex(source => new { source.UserId, source.Name }).IsUnique();
            entity.HasIndex(source => new { source.Enabled, source.LastSyncedAtMs });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(source => source.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(source => source.Version));
        });

        modelBuilder.Entity<KnowledgeDocument>(entity =>
        {
            entity.ToTable("KnowledgeDocuments");
            entity.HasKey(doc => doc.Id);
            entity.Property(doc => doc.SourceKind).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(doc => doc.Title).HasMaxLength(256).IsRequired();
            entity.Property(doc => doc.Content).HasMaxLength(500_000).IsRequired();
            entity.Property(doc => doc.ContentType).HasMaxLength(128).IsRequired();
            entity.Property(doc => doc.SourceRef).HasMaxLength(1_000);
            entity.Property(doc => doc.ContentSha256).HasMaxLength(64).IsRequired();
            entity.Property(doc => doc.TagsJson).HasMaxLength(4_000).IsRequired();
            entity.Property(doc => doc.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(doc => doc.LastError).HasMaxLength(1_000);
            entity.HasIndex(doc => new { doc.UserId, doc.UpdatedAtMs });
            entity.HasIndex(doc => new { doc.UserId, doc.FolderSourceId });
            entity.HasIndex(doc => new { doc.UserId, doc.SourceKind, doc.SourceRef })
                .IsUnique()
                .HasFilter("\"SourceRef\" IS NOT NULL");
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(doc => doc.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<KnowledgeFolderSource>()
                .WithMany()
                .HasForeignKey(doc => doc.FolderSourceId)
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureVersion(entity.Property(doc => doc.Version));
        });

        modelBuilder.Entity<KnowledgeChunk>(entity =>
        {
            entity.ToTable("KnowledgeChunks");
            entity.HasKey(chunk => chunk.Id);
            entity.Property(chunk => chunk.HeadingPath).HasMaxLength(512);
            entity.Property(chunk => chunk.Content).HasMaxLength(16_000).IsRequired();
            entity.Property(chunk => chunk.EmbeddingModel).HasMaxLength(128);
            entity.HasIndex(chunk => new { chunk.DocumentId, chunk.ChunkIndex }).IsUnique();
            entity.HasIndex(chunk => new { chunk.UserId, chunk.EmbeddingModel });
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(chunk => chunk.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<KnowledgeDocument>()
                .WithMany()
                .HasForeignKey(chunk => chunk.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        BumpVersions();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        BumpVersions();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private static void ConfigureVersion(PropertyBuilder<long> property)
    {
        property.IsConcurrencyToken();
        property.HasDefaultValue(0L);
    }

    private void BumpVersions()
    {
        foreach (var entry in ChangeTracker.Entries().Where(entry => entry.State == EntityState.Modified))
        {
            var version = entry.Metadata.FindProperty("Version");
            if (version is not null)
            {
                var original = (long)(entry.Property("Version").OriginalValue ?? 0L);
                var current = (long)(entry.Property("Version").CurrentValue ?? original);
                entry.Property("Version").CurrentValue = Math.Max(checked(original + 1L), current);
            }
        }
    }
}
