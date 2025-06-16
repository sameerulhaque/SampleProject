using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Finbuckle.MultiTenant.Abstractions;

namespace SampleProject.Infrastructure.Tenant
{
    //public class CustomTenantInfo : ITenantInfo
    //{
    //    public string? Id { get; set; } = default!;
    //    public string? Identifier { get; set; } = default!;
    //    public string? Name { get; set; } = default!;
    //    public string ConnectionString { get; set; } = default!;
    //}
    public class CustomTenantInfo : Finbuckle.MultiTenant.TenantInfo
    {
        public string? AdminEmail { get; set; }
        public string? LogoUrl { get; set; }
        public bool IsActive { get; set; }
        public DateTime? ValidUntil { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public string? ExtraProperties { get; set; }
        public string ConnectionString { get; set; } = default!;
    }
}
