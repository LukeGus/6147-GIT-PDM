using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal;
using Pdm.Portal.Auth;
using Pdm.Portal.Data;
using Pdm.Portal.Endpoints;
using Pdm.Portal.Events;
using Pdm.Portal.Gitea;
using Pdm.Portal.Indexing;
using Pdm.Portal.Locks;
using Pdm.Portal.Numbers;
using Pdm.Portal.Queries;
using Pdm.Portal.Storage;
using Pdm.Portal.Workflow;

var app = PortalApp.Build(args);
var command = args.FirstOrDefault(a => !a.StartsWith("--") && !a.Contains('='));
switch (command)
{
    case "migrate":
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
            await db.Database.MigrateAsync();
            Console.WriteLine("Database is up to date");
        }
        return 0;
    case "reindex":
        if (!args.Contains("--from-scratch"))
        {
            Console.Error.WriteLine("Use: Pdm.Portal reindex --from-scratch");
            return 2;
        }
        var opts = app.Services.GetRequiredService<IOptions<PortalOptions>>().Value;
        var indexer = app.Services.GetRequiredService<Indexer>();
        var failed = false;
        foreach (var repo in opts.Repos)
        {
            var r = await indexer.Run(repo, true, CancellationToken.None);
            Console.WriteLine($"{repo}: {r.Commits} commit(s) indexed{(r.Error == null ? "" : ", error: " + r.Error)}");
            failed |= r.Error != null && r.Error != "repo not found";
        }
        return failed ? 1 : 0;
    case null:
        await app.RunAsync();
        return 0;
    default:
        Console.Error.WriteLine($"Unknown command {command}. Commands: migrate, reindex --from-scratch");
        return 2;
}

public static class PortalApp
{
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configure?.Invoke(builder);
        var o = builder.Configuration.GetSection(PortalOptions.Section).Get<PortalOptions>() ?? new PortalOptions();
        if (!PortalOptions.TryAddinVersion(o.AddinMinVersion, out _))
            throw new InvalidOperationException("Set ADDIN_MIN_VERSION to three version numbers, for example 0.9.1.");
        builder.Services.Configure<PortalOptions>(builder.Configuration.GetSection(PortalOptions.Section));

        builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = Math.Max(o.MaxCheckInBytes, Math.Max(o.MaxShopFileBytes, o.MaxPreviewBytes)) + 1024 * 1024);

        builder.Services.AddDbContext<PortalDb>(db => db.UseNpgsql(o.Db).UseSnakeCaseNamingConvention());
        builder.Services.AddMemoryCache();
        builder.Services.AddHttpClient<GiteaClient>(c => c.Timeout = TimeSpan.FromSeconds(60));
        builder.Services.AddSingleton<EventHub>();
        builder.Services.AddSingleton<MetaValidator>();
        builder.Services.AddSingleton<Indexer>();
        builder.Services.AddSingleton<IndexQueue>();
        builder.Services.AddSingleton<Membership>();
        builder.Services.AddSingleton<FileStore>();
        builder.Services.AddScoped<NumberService>();
        builder.Services.AddScoped<LockService>();
        builder.Services.AddScoped<WorkflowService>();
        builder.Services.AddScoped<QueryService>();
        builder.Services.AddScoped<Pdm.Portal.Admin.AdminService>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<Pdm.Portal.Web.UserGitea>();
        builder.Services.AddScoped<Pdm.Portal.Web.WebWork>();
        builder.Services.AddScoped<Pdm.Portal.Web.DownloadSet>();
        builder.Services.AddSingleton<Pdm.Portal.Web.WebCommitter>();
        builder.Services.AddSingleton<Pdm.Portal.Web.Staging>();
        builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(f =>
        {
            f.MultipartBodyLengthLimit = o.MaxCheckInBytes + 1024 * 1024;
            f.ValueCountLimit = 1024;
        });
        if (o.BackgroundJobs)
        {
            builder.Services.AddHostedService<IndexWorker>();
            builder.Services.AddHostedService<LockPoller>();
            builder.Services.AddHostedService<ReservationJanitor>();
        }

        if (!string.IsNullOrEmpty(o.DataDir))
            builder.Services.AddDataProtection().SetApplicationName("pdm-portal")
                .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(o.DataDir, "keys")));

        builder.Services.AddAuthentication(PdmAuth.Scheme)
            .AddPolicyScheme(PdmAuth.Scheme, "Gitea token or cookie", p => p.ForwardDefaultSelector = ctx =>
                ctx.Request.Headers.Authorization.Count > 0 ? PdmAuth.Bearer : PdmAuth.Cookie)
            .AddScheme<AuthenticationSchemeOptions, GiteaBearerHandler>(PdmAuth.Bearer, null)
            .AddCookie(PdmAuth.Cookie, c =>
            {
                c.Cookie.Name = "pdm_session";
                c.Cookie.HttpOnly = true;
                c.Cookie.SameSite = SameSiteMode.Lax;
                c.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                c.ExpireTimeSpan = TimeSpan.FromHours(12);
                c.SlidingExpiration = true;
                c.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
                c.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
            });
        builder.Services.AddSingleton<IAuthorizationHandler, AccessHandler>();
        builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, PlainAuthResults>();
        var teamPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser().AddRequirements(new AccessRequirement(false)).Build();
        builder.Services.AddAuthorizationBuilder()
            .SetFallbackPolicy(teamPolicy)
            .AddPolicy(PdmAuth.TeamPolicy, teamPolicy)
            .AddPolicy(PdmAuth.AdminPolicy, p => p.RequireAuthenticatedUser().AddRequirements(new AccessRequirement(true)));

        // Caddy on the same server ends TLS. Trust its X-Forwarded headers (loopback only, the default) so
        // requests count as https and cookies get the Secure flag.
        builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(f =>
            f.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor |
                Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto);
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi(oa => oa.AddDocumentTransformer((doc, _, _) =>
        {
            doc.Info.Title = "6147 PDM portal API";
            doc.Info.Version = "1";
            doc.Info.Description = "Sign in with a Gitea token (Authorization: Bearer) or the portal cookie. " +
                $"Cookie requests that change data need the {PdmAuth.CsrfHeader} header.";
            return Task.CompletedTask;
        }));

        var app = builder.Build();
        app.UseForwardedHeaders();
        app.UseExceptionHandler(e => e.Run(async ctx =>
        {
            var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
            var (status, detail) = ex switch
            {
                PortalProblem p => (p.Status, p.Message),
                GiteaException => (502, "Gitea did not answer as expected. Try again in a minute."),
                BadHttpRequestException b => (b.StatusCode, "The request was not valid."),
                _ => (500, "Something went wrong on the server. Tell an admin."),
            };
            if (status >= 500) ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Portal").LogError(ex, "Request failed");
            await PlainAuthResults.Problem(ctx, status, detail);
        }));
        app.UseAuthentication();
        app.UseMiddleware<CsrfMiddleware>();
        app.UseMiddleware<ClientSeenMiddleware>();
        app.UseAuthorization();
        app.MapOpenApi("/api/openapi.json").RequireAuthorization(PdmAuth.TeamPolicy);
        Api.Map(app);
        return app;
    }
}
