using System;
using System.Collections.Generic;
using Finbuckle.MultiTenant.EntityFrameworkCore.Stores.EFCoreStore;
using Microsoft.EntityFrameworkCore;
using SampleProject.Infrastructure.Tenant;

namespace SampleProject.Infrastructure.EF.TenantDBEntities;

public partial class TenantContext : EFCoreStoreDbContext<Tenant>
{
    public TenantContext(DbContextOptions<TenantContext> options) : base(options)
    {
    }

    public virtual DbSet<Tenant> Tenant { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Tenant>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PK__Tenants__3214EC073B330F92");

            entity.HasIndex(e => e.Identifier, "UQ__Tenants__821FB01980626438").IsUnique();

            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.AdminEmail).HasMaxLength(256);
            entity.Property(e => e.ConnectionString).HasMaxLength(1024);
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("(getdate())")
                .HasColumnType("datetime");
            entity.Property(e => e.Identifier).HasMaxLength(128);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.LogoUrl).HasMaxLength(512);
            entity.Property(e => e.Name).HasMaxLength(256);
            entity.Property(e => e.UpdatedAt).HasColumnType("datetime");
            entity.Property(e => e.ValidUntil).HasColumnType("datetime");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
