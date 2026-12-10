using System.Text;

namespace Ledg.Api;

/// <summary>Serves the built web client and the two public values it needs to sign in.</summary>
public static class WebApp
{
    public static void UseWebApp(this WebApplication app)
    {
        var issuer = app.Configuration["LEDG_AUTH_ISSUER"] ?? "";
        var project = issuer.EndsWith("/auth/v1", StringComparison.Ordinal) ? issuer[..^"/auth/v1".Length] : "";
        var policy = $"default-src 'self'; connect-src 'self' {project}; img-src 'self' data:; font-src 'self' data:; "
            + "style-src 'self' 'unsafe-inline'; object-src 'none'; base-uri 'self'; frame-ancestors 'none'";
        app.Use((http, next) =>
        {
            http.Response.Headers.ContentSecurityPolicy = policy;
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return next(http);
        });
        app.UseDefaultFiles();
        app.UseStaticFiles(Files());
    }

    // the page names the script files of one build, so a cached copy would break after an update
    private static StaticFileOptions Files() => new()
    {
        OnPrepareResponse = file => { if (file.File.Name == "index.html") file.Context.Response.Headers.CacheControl = "no-cache"; },
    };

    public static void MapWebApp(this WebApplication app)
    {
        var issuer = app.Configuration["LEDG_AUTH_ISSUER"] ?? "";
        var key = app.Configuration["LEDG_AUTH_PUBLISHABLE_KEY"];
        if (key is not null && IsSecret(key))
        {
            app.Logger.LogError("LEDG_AUTH_PUBLISHABLE_KEY holds a secret key. It is not sent to browsers; set the publishable key.");
            key = null;
        }
        app.MapGet("/config.json", () => Results.Ok(new
        {
            supabaseUrl = issuer.EndsWith("/auth/v1", StringComparison.Ordinal) ? issuer[..^"/auth/v1".Length] : null,
            publishableKey = key,
        })).ExcludeFromDescription();
        // an unknown API address is an error, not a page of the app
        app.Map("/api/{**rest}", () => Results.NotFound()).ExcludeFromDescription();
        app.MapFallbackToFile("index.html", Files());
    }

    private static bool IsSecret(string key)
    {
        if (key.StartsWith("sb_secret_", StringComparison.Ordinal)) return true;
        var parts = key.Split('.');   // the older keys are tokens that name their role
        if (parts.Length != 3) return false;
        try
        {
            var body = parts[1].Replace('-', '+').Replace('_', '/');
            return Encoding.UTF8.GetString(Convert.FromBase64String(body.PadRight((body.Length + 3) / 4 * 4, '='))).Contains("service_role");
        }
        catch (FormatException) { return false; }
    }
}
