using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using Microsoft.Extensions.Logging;

namespace SampleProject.Infrastructure.Tenant
{
    public interface ITenantService
    {
        string GetTenantKey(string key);
        EF.TenantDBEntities.Tenant GetTenant();
    }

    public class TenantService : ITenantService
    {
        private readonly IMultiTenantContextAccessor<EF.TenantDBEntities.Tenant> _multiTenantContextAccessor;
        private readonly ILogger<TenantService> _logger;

        public TenantService(IMultiTenantContextAccessor<EF.TenantDBEntities.Tenant> multiTenantContextAccessor, ILogger<TenantService> logger)
        {
            _multiTenantContextAccessor = multiTenantContextAccessor;
            _logger = logger;
        }

        public string GetTenantKey(string key)
        {
            var tenantInfo = _multiTenantContextAccessor.MultiTenantContext?.TenantInfo;
            _logger.LogInformation($"Resolved Tenant: {tenantInfo?.Identifier}");
            return $"{tenantInfo?.Identifier ?? ""}:{key}";
        }

        public EF.TenantDBEntities.Tenant GetTenant()
        {
            return _multiTenantContextAccessor.MultiTenantContext?.TenantInfo ?? new EF.TenantDBEntities.Tenant();
        }
    }
}
