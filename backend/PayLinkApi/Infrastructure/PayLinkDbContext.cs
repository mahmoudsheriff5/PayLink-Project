
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.FraudChecks.Entities;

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
            entity.HasIndex(x => x.TopUpId).IsUnique();

            entity.HasOne(x => x.Wallet)
                .WithMany()
                .HasForeignKey(x => x.WalletId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.TopUp)
                .WithOne()
                .HasForeignKey<LedgerEntry>(x => x.TopUpId)
                .OnDelete(DeleteBehavior.Restrict);

            // PaymentId will receive its foreign-key relationship when Person 2's Payment entity is integrated.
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
