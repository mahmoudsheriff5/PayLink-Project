
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.BillerCatalog.Entities;
using PayLinkApi.Modules.FeesCommissions.Entities;
using PayLinkApi.Modules.FraudChecks.Entities;
using PayLinkApi.Modules.Notifications.Entities;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using PayLinkApi.Modules.Reconciliation.Entities;

namespace PayLinkApi.Infrastructure;

// Defines the database context, entity relationships, and database conventions for PayLink.
public class PayLinkDbContext : DbContext
{
    public PayLinkDbContext(DbContextOptions<PayLinkDbContext> options)
        : base(options)
    {
    }

    // Exposes the ten database tables owned by Person 1.
    public DbSet<User> Users => Set<User>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<Admin> Admins => Set<Admin>();
    public DbSet<SupportEmployee> SupportEmployees => Set<SupportEmployee>();
    public DbSet<SystemLimitConfig> SystemLimitConfigs => Set<SystemLimitConfig>();
    public DbSet<Wallet> Wallets => Set<Wallet>();
    public DbSet<WalletTopUp> WalletTopUps => Set<WalletTopUp>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    // Exposes the six database tables owned by Person 2.
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentInputValue> PaymentInputValues => Set<PaymentInputValue>();
    public DbSet<PaymentStatusHistory> PaymentStatusHistory => Set<PaymentStatusHistory>();
    public DbSet<FeeRule> FeeRules => Set<FeeRule>();
    public DbSet<Promotion> Promotions => Set<Promotion>();
    public DbSet<RefundRequest> RefundRequests => Set<RefundRequest>();

    // Exposes the three database tables owned by Person 3.
    public DbSet<Biller> Billers => Set<Biller>();
    public DbSet<BillerService> BillerServices => Set<BillerService>();
    public DbSet<BillerServiceField> BillerServiceFields => Set<BillerServiceField>();

    // Exposes the four database tables owned by Person 4.
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<RefundNotification> RefundNotifications => Set<RefundNotification>();
    public DbSet<SettlementBatch> SettlementBatches => Set<SettlementBatch>();
    public DbSet<SettlementRecord> SettlementRecords => Set<SettlementRecord>();

    // Applies shared MySQL column types to GUIDs and decimal values.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);

        configurationBuilder.Properties<Guid>()
            .HaveColumnType("char(36)");

        configurationBuilder.Properties<Guid?>()
            .HaveColumnType("char(36)");

        configurationBuilder.Properties<decimal>()
            .HavePrecision(14, 2);
    }

    // Defines table names, columns, primary keys, indexes, and relationships.
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // USERS
        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("users");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.FullName).HasColumnName("full_name").HasMaxLength(150).IsRequired();
            entity.Property(x => x.Phone).HasColumnName("phone").HasMaxLength(20).IsRequired();
            entity.Property(x => x.Email).HasColumnName("email").HasMaxLength(150).IsRequired();
            entity.Property(x => x.PasswordHash).HasColumnName("password_hash").HasMaxLength(255).IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp(6)");
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp(6)");

            entity.HasIndex(x => x.Phone).IsUnique();
            entity.HasIndex(x => x.Email).IsUnique();
        });

        // CUSTOMERS
        modelBuilder.Entity<Customer>(entity =>
        {
            entity.ToTable("customers");

            entity.HasKey(x => x.UserId);

            entity.Property(x => x.UserId).HasColumnName("user_id");
            entity.Property(x => x.VerificationLevel).HasColumnName("verification_level").HasMaxLength(20).IsRequired();
            entity.Property(x => x.VelocityBlockedUntil).HasColumnName("velocity_blocked_until").HasColumnType("timestamp(6)");
            entity.Property(x => x.ManualBlockReason).HasColumnName("manual_block_reason").HasColumnType("text");

            entity.HasOne(x => x.User)
                .WithOne()
                .HasForeignKey<Customer>(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // AGENTS
        modelBuilder.Entity<Agent>(entity =>
        {
            entity.ToTable("agents");

            entity.HasKey(x => x.UserId);

            entity.Property(x => x.UserId).HasColumnName("user_id");
            entity.Property(x => x.TerminalId).HasColumnName("terminal_id").HasMaxLength(50).IsRequired();
            entity.Property(x => x.CommissionRate).HasColumnName("commission_rate").HasPrecision(5, 4);

            entity.HasIndex(x => x.TerminalId).IsUnique();

            entity.HasOne(x => x.User)
                .WithOne()
                .HasForeignKey<Agent>(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // ADMINS
        modelBuilder.Entity<Admin>(entity =>
        {
            entity.ToTable("admins");

            entity.HasKey(x => x.UserId);

            entity.Property(x => x.UserId).HasColumnName("user_id");
            entity.Property(x => x.Department).HasColumnName("department").HasMaxLength(100).IsRequired();

            entity.HasOne(x => x.User)
                .WithOne()
                .HasForeignKey<Admin>(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // SUPPORT EMPLOYEES
        modelBuilder.Entity<SupportEmployee>(entity =>
        {
            entity.ToTable("support_employees");

            entity.HasKey(x => x.UserId);

            entity.Property(x => x.UserId).HasColumnName("user_id");
            entity.Property(x => x.SupportTier).HasColumnName("support_tier").HasMaxLength(50).IsRequired();

            entity.HasOne(x => x.User)
                .WithOne()
                .HasForeignKey<SupportEmployee>(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // SYSTEM LIMIT CONFIGS
        modelBuilder.Entity<SystemLimitConfig>(entity =>
        {
            entity.ToTable("system_limit_configs");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.VerificationLevel).HasColumnName("verification_level").HasMaxLength(20).IsRequired();
            entity.Property(x => x.SingleTxMinEgp).HasColumnName("single_tx_min_egp").HasPrecision(12, 2);
            entity.Property(x => x.SingleTxMaxEgp).HasColumnName("single_tx_max_egp").HasPrecision(12, 2);
            entity.Property(x => x.DailyLimitEgp).HasColumnName("daily_limit_egp").HasPrecision(12, 2);
            entity.Property(x => x.VelocityMaxCount).HasColumnName("velocity_max_count");
            entity.Property(x => x.VelocityWindowSec).HasColumnName("velocity_window_sec");
            entity.Property(x => x.VelocityBlockMin).HasColumnName("velocity_block_min");
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp(6)");

            entity.HasIndex(x => x.VerificationLevel).IsUnique();
        });

        // WALLETS
        modelBuilder.Entity<Wallet>(entity =>
        {
            entity.ToTable("wallets");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(x => x.WalletType).HasColumnName("wallet_type").HasMaxLength(20).IsRequired();
            entity.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
            entity.Property(x => x.AvailableBalance).HasColumnName("available_balance").HasPrecision(14, 2);
            entity.Property(x => x.HeldBalance).HasColumnName("held_balance").HasPrecision(14, 2);
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp(6)");

            // Each user can own at most one wallet; PLATFORM wallets can have a null owner.
            entity.HasIndex(x => x.OwnerUserId).IsUnique();

            entity.HasOne(x => x.OwnerUser)
                .WithOne()
                .HasForeignKey<Wallet>(x => x.OwnerUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // WALLET TOP UPS
        modelBuilder.Entity<WalletTopUp>(entity =>
        {
            entity.ToTable("wallet_top_ups");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.CustomerId).HasColumnName("customer_id");
            entity.Property(x => x.WalletId).HasColumnName("wallet_id");
            entity.Property(x => x.AgentId).HasColumnName("agent_id");
            entity.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(100).IsRequired();
            entity.Property(x => x.Method).HasColumnName("method").HasMaxLength(20).IsRequired();
            entity.Property(x => x.Amount).HasColumnName("amount").HasPrecision(14, 2);
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(x => x.ExternalReference).HasColumnName("external_reference").HasMaxLength(100);
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp(6)");

            entity.HasIndex(x => x.IdempotencyKey).IsUnique();

            entity.HasOne(x => x.Customer)
                .WithMany()
                .HasForeignKey(x => x.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.Wallet)
                .WithMany()
                .HasForeignKey(x => x.WalletId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.Agent)
                .WithMany()
                .HasForeignKey(x => x.AgentId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // LEDGER ENTRIES
        modelBuilder.Entity<LedgerEntry>(entity =>
        {
            entity.ToTable("ledger_entries");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.WalletId).HasColumnName("wallet_id");
            entity.Property(x => x.PaymentId).HasColumnName("payment_id");
            entity.Property(x => x.TopUpId).HasColumnName("top_up_id");
            entity.Property(x => x.EntryType).HasColumnName("entry_type").HasMaxLength(30).IsRequired();
            entity.Property(x => x.BalanceBucket).HasColumnName("balance_bucket").HasMaxLength(20).IsRequired();
            entity.Property(x => x.Amount).HasColumnName("amount").HasPrecision(14, 2);
            entity.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(100).IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp(6)");

            entity.HasIndex(x => x.IdempotencyKey).IsUnique();
            entity.HasIndex(x => x.PaymentId);
            entity.HasIndex(x => x.TopUpId).IsUnique();

            entity.HasOne(x => x.Wallet)
                .WithMany()
                .HasForeignKey(x => x.WalletId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.Payment)
                .WithMany(p => p.LedgerEntries)
                .HasForeignKey(x => x.PaymentId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.TopUp)
                .WithOne()
                .HasForeignKey<LedgerEntry>(x => x.TopUpId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // AUDIT LOGS
        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.ToTable("audit_logs");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
            entity.Property(x => x.ActorType).HasColumnName("actor_type").HasMaxLength(20).IsRequired();
            entity.Property(x => x.Action).HasColumnName("action").HasMaxLength(100).IsRequired();
            entity.Property(x => x.EntityType).HasColumnName("entity_type").HasMaxLength(50).IsRequired();
            entity.Property(x => x.EntityId).HasColumnName("entity_id");
            entity.Property(x => x.Reason).HasColumnName("reason").HasColumnType("text");
            entity.Property(x => x.MetadataJson).HasColumnName("metadata_json").HasColumnType("json");
            entity.Property(x => x.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamp(6)");

            entity.HasOne(x => x.ActorUser)
                .WithMany()
                .HasForeignKey(x => x.ActorUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // FEE RULES
        modelBuilder.Entity<FeeRule>(entity =>
        {
            entity.ToTable("fee_rules");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.ServiceId).HasColumnName("service_id");
            entity.Property(x => x.FeeType).HasColumnName("fee_type").HasMaxLength(20).IsRequired();
            entity.Property(x => x.FixedAmount).HasColumnName("fixed_amount").HasPrecision(10, 2);
            entity.Property(x => x.PercentageRate).HasColumnName("percentage_rate").HasPrecision(5, 4);
            entity.Property(x => x.MinFee).HasColumnName("min_fee").HasPrecision(10, 2);
            entity.Property(x => x.TierThreshold).HasColumnName("tier_threshold").HasPrecision(12, 2);
            entity.Property(x => x.TierLowFee).HasColumnName("tier_low_fee").HasPrecision(10, 2);
            entity.Property(x => x.TierHighFee).HasColumnName("tier_high_fee").HasPrecision(10, 2);
            entity.Property(x => x.IsActive).HasColumnName("is_active");
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp(6)");

            entity.HasIndex(x => x.ServiceId);
            // ServiceId will receive its foreign-key relationship when Person 3's BillerService entity is integrated.
        });

        // PROMOTIONS
        modelBuilder.Entity<Promotion>(entity =>
        {
            entity.ToTable("promotions");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.BillerId).HasColumnName("biller_id");
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
            entity.Property(x => x.StartsAt).HasColumnName("starts_at").HasColumnType("timestamp(6)");
            entity.Property(x => x.EndsAt).HasColumnName("ends_at").HasColumnType("timestamp(6)");
            entity.Property(x => x.IsActive).HasColumnName("is_active");

            entity.HasIndex(x => x.BillerId);
            // BillerId will receive its foreign-key relationship when Person 3's Biller entity is integrated.
        });

        // PAYMENTS
        modelBuilder.Entity<Payment>(entity =>
        {
            entity.ToTable("payments");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.ReferenceCode).HasColumnName("reference_code").HasMaxLength(50).IsRequired();
            entity.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(100).IsRequired();
            entity.Property(x => x.RequestPayloadHash).HasColumnName("request_payload_hash").HasMaxLength(64).IsRequired();
            entity.Property(x => x.CustomerId).HasColumnName("customer_id");
            entity.Property(x => x.AgentId).HasColumnName("agent_id");
            entity.Property(x => x.WalletId).HasColumnName("wallet_id");
            entity.Property(x => x.ServiceId).HasColumnName("service_id");
            entity.Property(x => x.BillAmount).HasColumnName("bill_amount").HasPrecision(14, 2);
            entity.Property(x => x.FeeAmount).HasColumnName("fee_amount").HasPrecision(14, 2);
            entity.Property(x => x.TotalAmount).HasColumnName("total_amount").HasPrecision(14, 2);
            entity.Property(x => x.CommissionAmount).HasColumnName("commission_amount").HasPrecision(14, 2);
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(x => x.BillerReference).HasColumnName("biller_reference").HasMaxLength(100);
            entity.Property(x => x.FailureReason).HasColumnName("failure_reason").HasColumnType("text");
            entity.Property(x => x.RetryCount).HasColumnName("retry_count");
            entity.Property(x => x.NextRetryAt).HasColumnName("next_retry_at").HasColumnType("timestamp(6)");
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp(6)");
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp(6)");

            entity.HasIndex(x => x.ReferenceCode).IsUnique();
            entity.HasIndex(x => x.IdempotencyKey).IsUnique();
            entity.HasIndex(x => x.ServiceId);
            entity.HasIndex(x => new { x.Status, x.NextRetryAt });

            entity.HasOne(x => x.Customer)
                .WithMany()
                .HasForeignKey(x => x.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.Agent)
                .WithMany()
                .HasForeignKey(x => x.AgentId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.Wallet)
                .WithMany()
                .HasForeignKey(x => x.WalletId)
                .OnDelete(DeleteBehavior.Restrict);

            // ServiceId will receive its foreign-key relationship when Person 3's BillerService entity is integrated.
        });

        // PAYMENT INPUT VALUES
        modelBuilder.Entity<PaymentInputValue>(entity =>
        {
            entity.ToTable("payment_input_values");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.PaymentId).HasColumnName("payment_id");
            entity.Property(x => x.ServiceFieldId).HasColumnName("service_field_id");
            entity.Property(x => x.FieldValue).HasColumnName("field_value").HasMaxLength(255).IsRequired();

            entity.HasIndex(x => x.ServiceFieldId);

            entity.HasOne(x => x.Payment)
                .WithMany(p => p.InputValues)
                .HasForeignKey(x => x.PaymentId)
                .OnDelete(DeleteBehavior.Restrict);

            // ServiceFieldId will receive its foreign-key relationship when Person 3's BillerServiceField entity is integrated.
        });

        // PAYMENT STATUS HISTORY
        modelBuilder.Entity<PaymentStatusHistory>(entity =>
        {
            entity.ToTable("payment_status_history");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.PaymentId).HasColumnName("payment_id");
            entity.Property(x => x.FromStatus).HasColumnName("from_status").HasMaxLength(20);
            entity.Property(x => x.ToStatus).HasColumnName("to_status").HasMaxLength(20).IsRequired();
            entity.Property(x => x.Reason).HasColumnName("reason").HasColumnType("text");
            entity.Property(x => x.ChangedByUserId).HasColumnName("changed_by_user_id");
            entity.Property(x => x.ChangedAt).HasColumnName("changed_at").HasColumnType("timestamp(6)");

            entity.HasOne(x => x.Payment)
                .WithMany(p => p.StatusHistory)
                .HasForeignKey(x => x.PaymentId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.ChangedByUser)
                .WithMany()
                .HasForeignKey(x => x.ChangedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // REFUND REQUESTS
        modelBuilder.Entity<RefundRequest>(entity =>
        {
            entity.ToTable("refund_requests");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.PaymentId).HasColumnName("payment_id");
            entity.Property(x => x.RequestedByUserId).HasColumnName("requested_by_user_id");
            entity.Property(x => x.ReviewedByUserId).HasColumnName("reviewed_by_user_id");
            entity.Property(x => x.Reason).HasColumnName("reason").HasColumnType("text").IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp(6)");
            entity.Property(x => x.ReviewedAt).HasColumnName("reviewed_at").HasColumnType("timestamp(6)");

            entity.HasOne(x => x.Payment)
                .WithMany(p => p.RefundRequests)
                .HasForeignKey(x => x.PaymentId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.RequestedByUser)
                .WithMany()
                .HasForeignKey(x => x.RequestedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.ReviewedBySupportEmployee)
                .WithMany()
                .HasForeignKey(x => x.ReviewedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // BILLERS
        modelBuilder.Entity<Biller>(entity =>
        {
            entity.ToTable("billers");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.Code).HasColumnName("code").HasMaxLength(50).IsRequired();
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
            entity.Property(x => x.Protocol).HasColumnName("protocol").HasMaxLength(30).IsRequired();
            entity.Property(x => x.EndpointUrl).HasColumnName("endpoint_url").HasMaxLength(255).IsRequired();
            entity.Property(x => x.TimeoutSeconds).HasColumnName("timeout_seconds");
            entity.Property(x => x.AdapterConfigJson).HasColumnName("adapter_config_json").HasColumnType("json");
            entity.Property(x => x.IsActive).HasColumnName("is_active");
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp(6)");
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp(6)");

            entity.HasIndex(x => x.Code).IsUnique();
        });

        // BILLER SERVICES
        modelBuilder.Entity<BillerService>(entity =>
        {
            entity.ToTable("biller_services");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.BillerId).HasColumnName("biller_id");
            entity.Property(x => x.Code).HasColumnName("code").HasMaxLength(50).IsRequired();
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
            entity.Property(x => x.MinAmount).HasColumnName("min_amount").HasPrecision(12, 2);
            entity.Property(x => x.MaxAmount).HasColumnName("max_amount").HasPrecision(12, 2);
            entity.Property(x => x.IsActive).HasColumnName("is_active");
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp(6)");

            entity.HasIndex(x => new { x.BillerId, x.Code }).IsUnique();

            entity.HasOne(x => x.Biller)
                .WithMany(b => b.Services)
                .HasForeignKey(x => x.BillerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // BILLER SERVICE FIELDS
        modelBuilder.Entity<BillerServiceField>(entity =>
        {
            entity.ToTable("biller_service_fields");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.ServiceId).HasColumnName("service_id");
            entity.Property(x => x.FieldKey).HasColumnName("field_key").HasMaxLength(50).IsRequired();
            entity.Property(x => x.DisplayLabel).HasColumnName("display_label").HasMaxLength(100).IsRequired();
            entity.Property(x => x.DataType).HasColumnName("data_type").HasMaxLength(20).IsRequired();
            entity.Property(x => x.ValidationRegex).HasColumnName("validation_regex").HasMaxLength(255);
            entity.Property(x => x.IsRequired).HasColumnName("is_required");
            entity.Property(x => x.DisplayOrder).HasColumnName("display_order");

            entity.HasIndex(x => new { x.ServiceId, x.FieldKey }).IsUnique();

            entity.HasOne(x => x.Service)
                .WithMany(s => s.Fields)
                .HasForeignKey(x => x.ServiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // NOTIFICATIONS
        modelBuilder.Entity<Notification>(entity =>
        {
            entity.ToTable("notifications");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.PaymentId).HasColumnName("payment_id");
            entity.Property(x => x.RecipientUserId).HasColumnName("recipient_user_id");
            entity.Property(x => x.Channel).HasColumnName("channel").HasMaxLength(20).IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(x => x.Message).HasColumnName("message").HasColumnType("text").IsRequired();
            entity.Property(x => x.AttemptCount).HasColumnName("attempt_count");
            entity.Property(x => x.NextRetryAt).HasColumnName("next_retry_at").HasColumnType("timestamp(6)");
            entity.Property(x => x.LastError).HasColumnName("last_error").HasColumnType("text");
            entity.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp(6)");
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp(6)");

            entity.HasIndex(x => x.RecipientUserId);
            entity.HasIndex(x => x.PaymentId);
            entity.HasIndex(x => new { x.Status, x.NextRetryAt });

            entity.HasOne(x => x.Payment)
                .WithMany()
                .HasForeignKey(x => x.PaymentId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.RecipientUser)
                .WithMany()
                .HasForeignKey(x => x.RecipientUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // REFUND NOTIFICATIONS
        modelBuilder.Entity<RefundNotification>(entity =>
        {
            entity.ToTable("refund_notifications");

            entity.HasKey(x => new { x.RefundRequestId, x.NotificationId });

            entity.Property(x => x.RefundRequestId).HasColumnName("refund_request_id");
            entity.Property(x => x.NotificationId).HasColumnName("notification_id");

            entity.HasOne(x => x.RefundRequest)
                .WithMany()
                .HasForeignKey(x => x.RefundRequestId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.Notification)
                .WithMany(n => n.RefundNotifications)
                .HasForeignKey(x => x.NotificationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // SETTLEMENT BATCHES
        modelBuilder.Entity<SettlementBatch>(entity =>
        {
            entity.ToTable("settlement_batches");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.BillerId).HasColumnName("biller_id");
            entity.Property(x => x.SettlementDate).HasColumnName("settlement_date").HasColumnType("date");
            entity.Property(x => x.FileName).HasColumnName("file_name").HasMaxLength(255).IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(x => x.ErrorDetails).HasColumnName("error_details").HasColumnType("text");
            entity.Property(x => x.ProcessedAt).HasColumnName("processed_at").HasColumnType("timestamp(6)");

            entity.HasIndex(x => new { x.BillerId, x.SettlementDate });

            entity.HasOne(x => x.Biller)
                .WithMany()
                .HasForeignKey(x => x.BillerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // SETTLEMENT RECORDS
        modelBuilder.Entity<SettlementRecord>(entity =>
        {
            entity.ToTable("settlement_records");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.BatchId).HasColumnName("batch_id");
            entity.Property(x => x.PaymentId).HasColumnName("payment_id");
            entity.Property(x => x.BillerReference).HasColumnName("biller_reference").HasMaxLength(100).IsRequired();
            entity.Property(x => x.SettledAmount).HasColumnName("settled_amount").HasPrecision(14, 2);
            entity.Property(x => x.ReconciliationStatus).HasColumnName("reconciliation_status").HasMaxLength(30).IsRequired();
            entity.Property(x => x.DiscrepancyNotes).HasColumnName("discrepancy_notes").HasColumnType("text");

            entity.HasIndex(x => x.BatchId);
            entity.HasIndex(x => x.PaymentId);
            entity.HasIndex(x => x.BillerReference);

            entity.HasOne(x => x.Batch)
                .WithMany(b => b.Records)
                .HasForeignKey(x => x.BatchId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.Payment)
                .WithMany()
                .HasForeignKey(x => x.PaymentId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}

// Creates PayLinkDbContext explicitly when EF Core runs migration commands.
public class PayLinkDbContextFactory
    : IDesignTimeDbContextFactory<PayLinkDbContext>
{
    public PayLinkDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets<PayLinkDbContextFactory>(optional: true)
            .AddEnvironmentVariables()
            .Build();

        var connectionString = configuration
            .GetConnectionString("PayLinkDatabase");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Connection string 'PayLinkDatabase' was not found.");
        }

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString,
                new MySqlServerVersion(new Version(8, 0, 0))
            )
            .Options;

        return new PayLinkDbContext(options);
    }
}
