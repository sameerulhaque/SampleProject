using SampleProject.API.InjectionUsages;
using Serilog;

{
    var builder = WebApplication.CreateBuilder(args);

    // Add services to the container.
    builder.Services.BaseRegister(builder.Configuration, builder.Host).Register(builder.Configuration);
    builder.Services.AddHttpClient();  // Add this line to register HttpClient
    builder.Host.UseSerilog();

    var app = builder.Build();

    app.BaseAppUse().AppUse(builder.Configuration);

    app.Run();
}
