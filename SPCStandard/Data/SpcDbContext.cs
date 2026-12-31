using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Models;

namespace SPCStandard.Data;

public class SpcDbContext(DbContextOptions<SpcDbContext> options) : IdentityDbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<Machine> Machines => Set<Machine>();
    public DbSet<StandardPartBatch> Batches => Set<StandardPartBatch>();
    public DbSet<StandardPart> Parts => Set<StandardPart>();
    public DbSet<StandardPartReplacement> Replacements => Set<StandardPartReplacement>();
    public DbSet<SpcTestItem> TestItems => Set<SpcTestItem>();
    public DbSet<StandardPartRuleItem> RuleItems => Set<StandardPartRuleItem>();
    public DbSet<SpcSettings> Settings => Set<SpcSettings>();
    public DbSet<ProductDayChartBaseline> ProductDayChartBaselines => Set<ProductDayChartBaseline>();
    public DbSet<SpcTest> Tests => Set<SpcTest>();
    public DbSet<MachineSpcStatus> MachineStatuses => Set<MachineSpcStatus>();
    public DbSet<MachineTemperatureStatus> TemperatureStatuses => Set<MachineTemperatureStatus>();
    public DbSet<MachineTemperature> MachineTemperatures => Set<MachineTemperature>();
    public DbSet<MachineTestNest> TestNests => Set<MachineTestNest>();
    public DbSet<TestNestTemperature> TestNestTemperatures => Set<TestNestTemperature>();
    public DbSet<XmlCollectionSettings> XmlCollectionSettings => Set<XmlCollectionSettings>();
    public DbSet<XmlCollectionRecord> XmlCollectionRecords => Set<XmlCollectionRecord>();
    public DbSet<AuditLog> Audits => Set<AuditLog>();
    public DbSet<TestUploadArtifact> Artifacts => Set<TestUploadArtifact>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.Entity<MachineTestNest>().HasIndex(x => new { x.MachineId, x.Name }).IsUnique();
        b.Entity<MachineTestNest>().HasOne(x => x.Machine).WithMany(x => x.TestNests).HasForeignKey(x => x.MachineId);
        b.Entity<TestNestTemperature>().HasKey(x => new { x.TestNestId, x.Temperature });
        b.Entity<TestNestTemperature>().HasOne(x => x.TestNest).WithMany(x => x.Temperatures).HasForeignKey(x => x.TestNestId);
        b.Entity<XmlCollectionSettings>().ToTable(t => t.HasCheckConstraint("CK_XmlCollectionSettings", "Id = 1"));
        b.Entity<XmlCollectionRecord>().HasIndex(x => x.ContentHash).IsUnique();
        b.Entity<MachineTemperature>().HasKey(x => new { x.MachineId, x.Temperature });
        b.Entity<MachineTemperature>().HasOne(x => x.Machine).WithMany(x => x.Temperatures).HasForeignKey(x => x.MachineId);
        b.Entity<Customer>().HasIndex(x => x.Name).IsUnique();
        b.Entity<Site>().HasIndex(x => x.Name).IsUnique();
        b.Entity<Machine>().HasIndex(x => x.Name).IsUnique();
        b.Entity<StandardPartBatch>().HasIndex(x => x.Name).IsUnique();
        b.Entity<StandardPart>().HasIndex(x => x.Name).IsUnique();
        b.Entity<SpcTestItem>().HasIndex(x => x.Name).IsUnique();
        b.Entity<Customer>().HasIndex(x => x.Code).IsUnique();
        b.Entity<Site>().HasIndex(x => x.Code).IsUnique();
        b.Entity<Machine>().HasIndex(x => x.Code).IsUnique();
        b.Entity<StandardPartBatch>().HasIndex(x => x.Code).IsUnique();
        b.Entity<StandardPart>().HasIndex(x => x.Code).IsUnique();
        b.Entity<StandardPart>().HasOne(x => x.Batch).WithMany().HasForeignKey(x => x.BatchId);
        b.Entity<SpcTestItem>().HasIndex(x => x.Code).IsUnique();
        b.Entity<StandardPartReplacement>().HasOne(x => x.OldPart).WithMany().HasForeignKey(x => x.OldPartId);
        b.Entity<StandardPartReplacement>().HasOne(x => x.NewPart).WithMany().HasForeignKey(x => x.NewPartId);
        b.Entity<StandardPartReplacement>().HasIndex(x => x.OldPartId).IsUnique();
        b.Entity<StandardPartReplacement>().ToTable(t => t.HasCheckConstraint("CK_Replacement_Different", "OldPartId <> NewPartId"));
        b.Entity<StandardPartRuleItem>().HasOne(x => x.StandardPart).WithMany(x => x.RuleItems).HasForeignKey(x => x.StandardPartId);
        b.Entity<StandardPartRuleItem>().HasOne(x => x.TestItem).WithMany().HasForeignKey(x => x.TestItemId);
        b.Entity<StandardPartRuleItem>().HasIndex(x => new { x.StandardPartId, x.Temperature, x.TestItemId }).IsUnique();
        b.Entity<SpcSettings>().ToTable(t => t.HasCheckConstraint("CK_Settings", "Id = 1 AND ValidityMinutes > 0 AND ValidityMinutes <= 525600"));
        b.Entity<SpcSettings>().Property(x => x.PassWindowMinutes).HasDefaultValue(10);
        b.Entity<ProductDayChartBaseline>().ToTable(t => t.HasCheckConstraint(
            "CK_ProductDayChartBaseline_Sigma", "Sigma > 0"));
        b.Entity<ProductDayChartBaseline>().ToTable(t => t.HasCheckConstraint(
            "CK_ProductDayChartBaseline_MinimumSamples", "MinimumSamples > 0"));
        b.Entity<ProductDayChartBaseline>().ToTable(t => t.HasCheckConstraint(
            "CK_ProductDayChartBaseline_EffectiveRange",
            "EffectiveToUtc IS NULL OR EffectiveToUtc > EffectiveFromUtc"));
        b.Entity<ProductDayChartBaseline>().HasIndex(x => new
        {
            x.ProductName, x.TesterName, x.SiteName, x.TestNest, x.Temperature,
            x.Parameter, x.Unit, x.EffectiveFromUtc, x.EffectiveToUtc
        });
        b.Entity<SpcTest>().HasIndex(x => new { x.Actor, x.RequestId }).IsUnique();
        b.Entity<SpcTest>().HasIndex(x => x.TestNo).IsUnique();
        b.Entity<SpcTest>().HasIndex(x => new { x.MachineId, x.ReceivedAt });
        b.Entity<SpcTest>().HasIndex(x => new { x.MachineId, x.TestedAt, x.ReceivedAt });
        b.Entity<SpcStandardPartTest>().HasIndex(x => new { x.SpcTestId, x.StandardPartId, x.TestNestId, x.Temperature }).IsUnique();
        b.Entity<SpcStandardPartTest>().HasIndex(x => new { x.SerialNumberSnapshot, x.Temperature, x.TestNestId });
        b.Entity<SpcTestResult>().HasOne(x => x.PartTest).WithMany(x => x.Results).HasForeignKey(x => x.PartTestId);
        b.Entity<MachineSpcStatus>().HasKey(x => x.MachineId);
        b.Entity<MachineSpcStatus>().HasOne(x => x.Machine).WithOne().HasForeignKey<MachineSpcStatus>(x => x.MachineId);
        b.Entity<MachineSpcStatus>().HasOne(x => x.LastTest).WithMany().HasForeignKey(x => x.LastTestId);
        b.Entity<MachineSpcStatus>().Property(x => x.Revision).IsConcurrencyToken();
        b.Entity<MachineSpcStatus>().HasIndex(x => new { x.Status, x.ExpireAt });
        b.Entity<MachineTemperatureStatus>().HasKey(x => new { x.TestNestId, x.Temperature });
        b.Entity<MachineTemperatureStatus>().HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineId);
        b.Entity<MachineTemperatureStatus>().HasOne(x => x.LastTest).WithMany().HasForeignKey(x => x.LastTestId);
        b.Entity<TestUploadArtifact>().HasOne(x => x.SpcTest).WithOne(x => x.Artifact).HasForeignKey<TestUploadArtifact>(x => x.SpcTestId);
        foreach (var fk in b.Model.GetEntityTypes().SelectMany(x => x.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.Restrict;
    }

    private void GuardHistory()
    {
        foreach (var e in ChangeTracker.Entries())
        {
            if (e.State == EntityState.Deleted && e.Entity.GetType().Namespace == typeof(SpcTest).Namespace
                && e.Entity is not StandardPartRuleItem)
                throw new InvalidOperationException("业务历史和资产不允许物理删除。");
            if (e.State == EntityState.Modified && e.Entity is SpcTest or SpcStandardPartTest or SpcTestResult or TestUploadArtifact or AuditLog or StandardPartReplacement)
                throw new InvalidOperationException("历史记录不允许修改。");
        }
    }
    public override int SaveChanges(bool acceptAllChangesOnSuccess) { GuardHistory(); return base.SaveChanges(acceptAllChangesOnSuccess); }
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    { GuardHistory(); return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }
}
