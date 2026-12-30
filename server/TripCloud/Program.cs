using System.Net;
using Microsoft.AspNetCore.ResponseCompression;
using System.IO.Compression;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TripCloud;

if (args is ["--set-admin-password"])
{
    var directory = Environment.GetEnvironmentVariable("Cloud__Directory");
    if (string.IsNullOrWhiteSpace(directory) || !Console.IsInputRedirected)
        throw new InvalidOperationException("Set Cloud__Directory and supply the new password on standard input.");
    Directory.CreateDirectory(directory);
    new AdminAccess(directory, TimeProvider.System).SetPassword(Console.ReadLine() ?? "");
    return;
}

var app = CloudHost.Create(args);
await app.RunAsync();

namespace TripCloud
{
    public static class CloudHost
    {
        public static WebApplication Create(string[] args, Action<WebApplicationBuilder>? configure = null)
        {
            var builder = WebApplication.CreateBuilder(args);
            configure?.Invoke(builder);
            var config = builder.Configuration;
            var port = config.GetValue("Cloud:Port", 5138);
            var folder = Path.GetFullPath(config["Cloud:Directory"] ?? Path.Combine(builder.Environment.ContentRootPath, "data"));
            if (!builder.Services.Any(d => d.ServiceType == typeof(TimeProvider))) builder.Services.AddSingleton(TimeProvider.System);
            var admin = new Admin(config, folder);
            var key = Convert.FromBase64String(Required(config, "Cloud:StorageKey"));
            if (key.Length != 32) throw new InvalidOperationException("Cloud:StorageKey requires 32 random bytes in Base64.");
            Directory.CreateDirectory(folder);
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(folder, "cloud.db"), ForeignKeys = true, DefaultTimeout = 5
            };
            builder.WebHost.ConfigureKestrel(server =>
            {
                server.Listen(IPAddress.Loopback, port);
                if (admin.Enabled) server.Listen(IPAddress.Loopback, admin.Port);
                server.AddServerHeader = false;
                server.Limits.MaxRequestBodySize = 4096;
                server.Limits.MaxConcurrentConnections = 48;
            });
            builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
            builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
            var services = builder.Services;
            services.AddResponseCompression(options =>
            {
                options.EnableForHttps = true;
                options.Providers.Add<GzipCompressionProvider>();
            });
            services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
            services.AddDbContext<Store>(options => options.UseSqlite(connection.ToString()));
            services.AddIdentityCore<Account>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Password.RequiredLength = Accounts.MinimumPasswordLength;
                o.Password.RequiredUniqueChars = 1;
                o.Password.RequireDigit = o.Password.RequireUppercase = o.Password.RequireLowercase = o.Password.RequireNonAlphanumeric = false;
                o.Lockout.MaxFailedAccessAttempts = 6;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
            }).AddEntityFrameworkStores<Store>();
            services.Configure<PasswordHasherOptions>(o => o.IterationCount = 220_000);
            services.AddSingleton(sp => new DummyPassword(new PasswordHasher<Account>(
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PasswordHasherOptions>>())));
            services.AddScoped<Chat>();
            services.AddSingleton(new Vault(key, folder));
            services.AddHostedService<ExpiryWorker>();
            services.AddHostedService<ShareExpiry>();
            services.AddRateLimiter(o =>
            {
                o.RejectionStatusCode = 429;
                o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                    context.Request.Path == "/admin/login" || context.Request.Path == "/admin/api/password" ||
                    context.Request.Path.StartsWithSegments("/v1/auth") ||
                    context.Request.Path.StartsWithSegments("/v1/account/password") ||
                    context.Request.Path.StartsWithSegments("/v1/account/close")
                    ? RateLimitPartition.GetConcurrencyLimiter("password", _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = 2, QueueLimit = 3, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                    })
                    : RateLimitPartition.GetNoLimiter("other"));
                o.AddPolicy("auth", c => RateLimitPartition.GetSlidingWindowLimiter(
                    c.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 20, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0
                    }));
                o.AddConcurrencyLimiter("poll", limits => limits.PermitLimit = 20);
                o.AddConcurrencyLimiter("images", limits => limits.PermitLimit = 1);
                o.AddConcurrencyLimiter("sync", limits =>
                {
                    limits.PermitLimit = 2;
                    limits.QueueLimit = 4;
                });
            });
            var app = builder.Build();
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<Store>();
                db.Database.EnsureCreated();
                db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
                scope.ServiceProvider.GetRequiredService<Vault>().VerifyKey(db);
                TripTime.Install(db, scope.ServiceProvider.GetRequiredService<Vault>(), scope.ServiceProvider.GetRequiredService<TimeProvider>());
            }
            // Compress only static resources and user-owned, non-reflecting trip downloads.
            app.UseWhen(c => HttpMethods.IsGet(c.Request.Method) &&
                (c.Request.Path.StartsWithSegments("/v1/sync/trip") ||
                 c.Request.Path == "/admin" || c.Request.Path == "/admin/site.js" || c.Request.Path == "/admin/site.css"),
                branch => branch.UseResponseCompression());
            var visits = new VisitCounters();
            var timer = new Timer(_ => visits.Flush(app.Logger), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
            app.Lifetime.ApplicationStopped.Register(timer.Dispose);
            app.Use(visits.Count);
            app.Use(admin.Route);
            app.UseForwardedHeaders(new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                ForwardLimit = 1
            });
            app.Use(async (context, next) =>
            {
                if (!(admin.Enabled && context.Connection.LocalPort == admin.Port) && !context.Request.IsHttps)
                {
                    context.Response.StatusCode = 400;
                    return;
                }
                await next();
            });
            app.Use(async (ctx,next) =>
            {
                if (ctx.Request.Path.StartsWithSegments("/v1/chat/shares") && ctx.Request.Path.Value!.EndsWith("/ops",StringComparison.OrdinalIgnoreCase)
                    && ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is {IsReadOnly:false} limit)
                    limit.MaxRequestBodySize=10*1024*1024;
                await next();
            });
            app.UseRateLimiter();
            app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
            app.MapAccounts();
            app.MapSync();
            Chat.Map(app);
            if (admin.Enabled) admin.Map(app);
            return app;
        }

        private static string Required(IConfiguration config, string key) =>
            !string.IsNullOrWhiteSpace(config[key]) ? config[key]! : throw new InvalidOperationException($"Missing configuration: {key}");
    }
}
