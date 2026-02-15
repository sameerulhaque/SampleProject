using Microsoft.EntityFrameworkCore;
using SampleProject.API.StockRecommendation;
using SampleProject.API.StockRecommendation.Api;
using SampleProject.API.StockRecommendation.Scoring;
using SampleProject.Infrastructure.Dapper;
using SampleProject.Infrastructure.EF;
using SampleProject.Infrastructure.EF.Entities;
using SampleProject.Infrastructure.EF.TenantDBEntities;
using SampleProject.Infrastructure.Tenant;
using Serilog;

namespace SampleProject.API.InjectionUsages;


public static class DependencyInjection
{
    public static IServiceCollection Register(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .RegisterDBContext(configuration)
            //.RegisterMarketDataClients(configuration)
            .RegisterAuthentication();
        //.RegisterValidator()
        //.RegisterSwagger();

        return services;
    }

    //private static IServiceCollection RegisterValidator(this IServiceCollection services)
    //{
    //    services.AddValidatorsFromAssemblyContaining(typeof(SampleModelMapper));

    //    return services;
    //}

    private static IServiceCollection RegisterDBContext(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<TenantContext>(options =>
            options.UseSqlServer(configuration.GetConnectionString("TenantDbConnection")));
        services.AddDbContext<VuexyContext>((serviceProvider, options) =>
        {
            var tenantInfo = serviceProvider.GetRequiredService<ITenantService>();
            options.UseSqlServer(tenantInfo.GetTenant()?.ConnectionString);
            options.AddInterceptors(new CommandInterceptor());
        });
        services.AddScoped(typeof(ICustomDbContextFactory<>), typeof(CustomDbContextFactory<>));
        services.AddScoped(typeof(ContextManager<>));
        services.AddScoped(typeof(IContextManagerFactory<>), typeof(ContextManagerFactory<>));

        services.AddScoped<IDapperDbConnectionFactory, DapperDbConnectionFactory>();
        return services;
    }

    private static IServiceCollection RegisterAuthentication(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            .AddPolicy("CanDeletePolicy", policy =>
            policy.RequireClaim("Permissions", "CanDelete"));

        return services;
    }

    private static IServiceCollection RegisterMarketDataClients(
     this IServiceCollection services,
     IConfiguration configuration)
    {
        // -------------------------
        // PSX DPS (EOD + Intraday)
        // -------------------------
        services.AddHttpClient<PsxDpsClient>(client =>
        {
            client.BaseAddress = new Uri(
                configuration["PSX:DpsBaseUrl"] ?? "https://dps.psx.com.pk/");
            client.Timeout = TimeSpan.FromSeconds(20);
        });

        // -------------------------
        // KHISTOCKS (Fundamentals / Ratios)
        // -------------------------
        services.AddHttpClient<KhistocksClient>(client =>
        {
            client.BaseAddress = new Uri(
                configuration["PSX:KhistocksBaseUrl"] ?? "https://khistocks.com/");
            client.Timeout = TimeSpan.FromSeconds(20);
        });

        // -------------------------
        // SARMAAYA (Company / Sector / Market)
        // -------------------------
        services.AddHttpClient<SarmaayaClient>(client =>
        {
            client.BaseAddress = new Uri(
                configuration["PSX:SarmaayaBaseUrl"] ?? "https://sarmaaya.pk/");
            client.Timeout = TimeSpan.FromSeconds(20);
        });

        return services;
    }




    //private static IServiceCollection RegisterSwagger(this IServiceCollection services)
    //{
    //    services.AddSwaggerExamplesFromAssemblyOf(typeof(SampleModelMapper));

    //    return services;
    //}
}
