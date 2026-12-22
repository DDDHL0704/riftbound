using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Riftbound.Api;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class WebClientFilesTests : IAsyncLifetime
{
    private static readonly string Script = string.Concat(Enumerable.Range(0, 2000).Select(i => $"const c{i} = {i};\n"));
    private readonly string root = Directory.CreateTempSubdirectory("riftbound-web-").FullName;
    private WebApplication app = null!;
    private HttpClient browser = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(root, "assets"));
        foreach (var (name, text) in new[] { ("index.html", "<main>page</main>"), ("assets/index-B6d2r1Po.js", Script), ("cards.json", "[]") })
            await File.WriteAllTextAsync(Path.Combine(root, name), text);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = root });
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        WebClientFiles.AddCompression(builder.Services);
        app = builder.Build();
        app.UseResponseCompression();
        WebClientFiles.Use(app);
        app.MapGet("/frames", () => Results.Json(Enumerable.Repeat("a frame", 1000)));
        WebClientFiles.MapFallback(app);
        await app.StartAsync();
        browser = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None }) { BaseAddress = new Uri(app.Urls.Single()) };
    }

    public async Task DisposeAsync()
    {
        browser.Dispose();
        await app.DisposeAsync();
        Directory.Delete(root, recursive: true);
    }

    // What browsers ask for: gzip over plain http, brotli as well over https.
    [Theory]
    [InlineData("/assets/index-B6d2r1Po.js", "gzip, deflate", "gzip")]
    [InlineData("/assets/index-B6d2r1Po.js", "gzip, deflate, br, zstd", "br")]
    [InlineData("/frames", "gzip, deflate", "gzip")]
    public async Task WhatThePageLoadsComesCompressed(string path, string asked, string encoding)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.AcceptEncoding.ParseAdd(asked);
        using var response = await browser.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([encoding], response.Content.Headers.ContentEncoding);
        var sent = await response.Content.ReadAsByteArrayAsync();
        var packed = new MemoryStream(sent);
        using var text = new StreamReader(encoding == "br"
            ? new BrotliStream(packed, CompressionMode.Decompress) : new GZipStream(packed, CompressionMode.Decompress));
        var whole = await text.ReadToEndAsync();
        Assert.True(sent.Length * 3 < whole.Length, $"{sent.Length} of {whole.Length} bytes");
        if (path.EndsWith(".js", StringComparison.Ordinal)) Assert.Equal(Script, whole);
    }

    [Fact]
    public async Task OnlyFilesNamedAfterTheirContentAreKeptWithoutAsking()
    {
        using (var script = await browser.GetAsync("/assets/index-B6d2r1Po.js"))
            Assert.Equal("public, max-age=31536000, immutable", script.Headers.CacheControl!.ToString());
        // The page itself, also at an address of its own, and the card data: a new release shows at the next visit.
        foreach (var path in new[] { "/", "/index.html", "/room/RB-ABC", "/cards.json" })
        {
            using var first = await browser.GetAsync(path);
            Assert.Equal((HttpStatusCode.OK, "no-cache"), (first.StatusCode, first.Headers.CacheControl!.ToString()));
            using var again = new HttpRequestMessage(HttpMethod.Get, path) { Headers = { IfNoneMatch = { new EntityTagHeaderValue(first.Headers.ETag!.Tag) } } };
            using var second = await browser.SendAsync(again);
            Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
        }
        // The script of an earlier release is gone; the page must not come in its place.
        using var old = await browser.GetAsync("/assets/index-old.js");
        Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
    }
}
