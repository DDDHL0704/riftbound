using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;

namespace Riftbound.Api;

/// <summary>The web client's files: sent compressed, and kept by the browser for as long as their names allow.</summary>
internal static class WebClientFiles
{
    // vite names a script or a style after its content, so a kept one is never outdated. The other files keep their
    // names from release to release: the browser asks each time and mostly gets a short "not modified".
    private static readonly StaticFileOptions Options = new()
    {
        OnPrepareResponse = file => file.Context.Response.Headers.CacheControl =
            file.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache"
    };

    /// <summary>Also of what the endpoints answer: the frames of a replay shrink most.</summary>
    internal static void AddCompression(IServiceCollection services)
    {
        services.AddResponseCompression();
        // One step above the default: the page's script, styles and card data go from 1.8 MB to under 0.4.
        services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);
    }

    internal static void Use(WebApplication app)
    {
        app.UseDefaultFiles();
        app.UseStaticFiles(Options);
    }

    internal static void MapFallback(WebApplication app) => app.MapFallbackToFile("index.html", Options);
}
