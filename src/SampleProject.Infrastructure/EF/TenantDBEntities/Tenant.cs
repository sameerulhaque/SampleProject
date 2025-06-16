using System;
using System.Collections.Generic;

namespace SampleProject.Infrastructure.EF.TenantDBEntities;

public class Tenant : Finbuckle.MultiTenant.TenantInfo
{
    public string ConnectionString { get; set; } = null!;

    public string? AdminEmail { get; set; }

    public string? LogoUrl { get; set; }

    public bool IsActive { get; set; }

    public DateTime? ValidUntil { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public string? ExtraProperties { get; set; }
}
