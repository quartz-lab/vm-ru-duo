using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Duo;

if (args is ["--previous"])
{
    File.WriteAllText(Path.Combine(Diagnostics.Root, "qa-rollback.txt"), "previous");
    return;
}

if (args is ["--update-test", var executable, var version])
{
    var archive = new FileInfo(Path.GetFullPath(executable));
    var asset = new ReleaseAsset(archive.Name, new Uri("https://example.invalid/"), Storage.Hash(archive.FullName),
        archive.Length);
    var cache = Path.Combine(Diagnostics.Root, "app", "downloads");
    Directory.CreateDirectory(cache);
    File.Copy(archive.FullName, Path.Combine(cache, asset.Sha256), overwrite: true);
    await LauncherUpdate.BeginAsync(new LauncherRelease("v1.2.0", "QA", asset, Version.Parse(version)),
        Console.WriteLine, CancellationToken.None);
    return;
}

if (args is ["--verify-pack", var packDirectory, var packTag, var manifestSha, var payloadSha])
{
    PackPublisher.VerifyDraft(packDirectory, packTag, manifestSha, payloadSha, CancellationToken.None);
    Console.WriteLine($"Verified manifest and payload for {packTag}.");
    return;
}

var cacheRoot = Path.Combine(Path.GetTempPath(), "vmru-check-" + Guid.NewGuid().ToString("N"));
new PackChannel("pack-1.4.2-123456abcdef", ["pack-1.4.1-abcdef123456", "v1.4.0"]).Validate();
Check(PackChannel.VersionOf("pack-1.4.2-123456abcdef") == "1.4.2" &&
    PackSnapshot.NextVersion("1.4.2") == "1.4.3", "Pack updates and rollbacks advance independently.");
Check(!PackChannel.IsReleaseTag("pack-1.4.2-../../v1.4.0"), "Rejected an invalid channel tag.");
Check(PackSnapshot.GaleDestination("wrapper/plugins/folder/mod.dll", "Author-Package") ==
    "BepInEx/plugins/Author-Package/folder/mod.dll", "Mapped Gale's flattened plugin directory.");
Check(PackSnapshot.GaleDestination("wrapper/config/settings.cfg", "Author-Package") ==
    "BepInEx/config/settings.cfg", "Mapped Gale's shared config directory.");
Check(PackSnapshot.GaleDestination("BepInExPack/BepInEx/core/BepInEx.dll", "denikson-BepInExPack_Valheim") ==
    "BepInEx/core/BepInEx.dll", "Mapped Gale's Valheim BepInEx package.");
var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
var port = ((IPEndPoint)listener.LocalEndpoint).Port;
listener.Stop();
using var server = new HttpListener();
server.Prefixes.Add($"http://127.0.0.1:{port}/");
server.Start();
using var stop = new CancellationTokenSource();

var origin = new Uri($"http://127.0.0.1:{port}/");
var data = SHA256.HashData(Encoding.UTF8.GetBytes("VM-RU Duo")).SelectMany(b =>
    Enumerable.Repeat(b, 8192)).ToArray();
var hash = Convert.ToHexStringLower(SHA256.HashData(data));
var requests = new List<string?>();
var serverTask = Task.Run(async () =>
{
    while (server.IsListening)
    {
        HttpListenerContext context;
        try { context = await server.GetContextAsync(); }
        catch (HttpListenerException) when (stop.IsCancellationRequested) { break; }
        using var response = context.Response;
        var range = context.Request.Headers["Range"];
        lock (requests) requests.Add(range);
        if (context.Request.Url!.AbsolutePath == "/bad")
        {
            response.StatusCode = 404;
            continue;
        }
        try
        {
            if (range is null)
            {
                response.ContentLength64 = data.Length;
                await response.OutputStream.WriteAsync(data.AsMemory(0, 16384));
                response.Abort();
                continue;
            }

            var start = int.Parse(range[6..^1]);
            var length = Math.Min(32768, data.Length - start);
            response.StatusCode = 206;
            response.Headers["Content-Range"] = $"bytes {start}-{start + length - 1}/{data.Length}";
            response.ContentLength64 = length;
            await response.OutputStream.WriteAsync(data.AsMemory(start, length));
        }
        catch (Exception ex) when (ex is IOException or HttpListenerException) { }
    }
});

try
{
    var asset = new ReleaseAsset("test", new Uri(origin, "package"), hash, data.Length);
    using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    try
    {
        await new ReleaseFeed(cacheRoot).CachedAsync(asset, cancel.Token,
            (received, _, _) => { if (received > 0) cancel.Cancel(); });
        throw new Exception("Interrupted download was accepted.");
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    var partial = Path.Combine(cacheRoot, hash + ".partial");
    Check(File.Exists(partial) && new FileInfo(partial).Length is > 0 and < 262144, "Partial data survived.");
    var file = await new ReleaseFeed(cacheRoot).CachedAsync(asset, CancellationToken.None);
    Check(Storage.Hash(file) == hash && !File.Exists(partial), "Interrupted download resumed and passed SHA-256.");
    int count;
    lock (requests)
    {
        Check(requests.Count(value => value != null) > 2, "Bounded HTTP 206 ranges were accepted consecutively.");
        count = requests.Count;
    }
    await new ReleaseFeed(cacheRoot).CachedAsync(asset, CancellationToken.None, offline: true);
    try
    {
        await new ReleaseFeed(cacheRoot).CachedAsync(asset with { Sha256 = new string('0', 64) },
            CancellationToken.None, offline: true);
        throw new Exception("Offline cache miss was accepted.");
    }
    catch (PackageDownloadException) { }
    lock (requests) Check(requests.Count == count, "Offline cache hit and miss made no HTTP requests.");

    try
    {
        await new ReleaseFeed(cacheRoot).CachedAsync(asset with { Url = new Uri(origin, "bad"),
            Sha256 = new string('1', 64) }, CancellationToken.None);
        throw new Exception("HTTP 404 was accepted.");
    }
    catch (PackageDownloadException ex) when (ex.InnerException is HttpRequestException
        { StatusCode: HttpStatusCode.NotFound }) { }
    lock (requests) Check(requests.Count == count + 1, "HTTP 404 stopped without retrying.");

    const string packageName = "Author-Dependency-1.2.0";
    var source = Path.Combine(cacheRoot, "cache", "Author-Dependency", "1.2.0", "BepInEx", "plugins", "mod.dll");
    Directory.CreateDirectory(Path.GetDirectoryName(source)!);
    File.WriteAllBytes(source, data);
    var package = new Package(packageName, "https://thunderstore.io/package/download/Author/Dependency/1.2.0/",
        hash, JsonSerializer.SerializeToElement(new { enabled = true }));
    var managed = new ManagedFile("BepInEx/plugins/mod.dll", packageName, "mod.dll", hash, null, null);
    var feed = new ReleaseFeed(cacheRoot, cacheRoot);
    Check(feed.ExtractedGaleFile(package, managed, CancellationToken.None) == source,
        "Found a verified file in Gale's extracted package cache.");
    File.AppendAllText(source, "bad");
    Check(feed.ExtractedGaleFile(package, managed, CancellationToken.None) is null,
        "Rejected a damaged file from Gale's cache.");
    Diagnostics.Write("https://example.invalid/a?arbitrary=qa-protected-value");
    Diagnostics.Warn("password=qa-protected-value");
    Check(!File.ReadAllText(Diagnostics.SessionPath).Contains("qa-protected-value"), "Log removed credentials.");
}
finally
{
    stop.Cancel();
    server.Stop();
    await serverTask;
    if (Directory.Exists(cacheRoot)) Directory.Delete(cacheRoot, recursive: true);
}

static void Check(bool success, string message)
{
    if (!success) throw new Exception(message);
    Console.WriteLine(message);
}
