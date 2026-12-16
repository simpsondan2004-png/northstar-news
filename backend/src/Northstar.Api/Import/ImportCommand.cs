using System.Text.Json;
using Northstar.Api.Ingestion;
using Northstar.Api.Stories;

namespace Northstar.Api.Import;

public static class ImportCommand
{
    /// <summary>Usage: import [--articles path] [--images path]. Returns a process exit code.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args, CancellationToken ct = default)
    {
        string? articles = null, images = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--articles" && i + 1 < args.Length) articles = args[++i];
            else if (args[i] == "--images" && i + 1 < args.Length) images = args[++i];
            else { Console.Error.WriteLine($"Unknown or incomplete argument: {args[i]}"); return 2; }
        }
        if (articles is null && images is null) { Console.Error.WriteLine("Usage: import [--articles <path>] [--images <path>]"); return 2; }
        foreach (var p in new[] { articles, images }.OfType<string>())
            if (!File.Exists(p)) { Console.Error.WriteLine($"File not found: {p}"); return 2; }

        var connectionString = services.GetRequiredService<IConfiguration>().GetConnectionString("Northstar")!;
        await using var lease = await IngestLock.TryAcquireAsync(connectionString, ct);
        if (lease is null)
        {
            Console.Error.WriteLine("An ingest run holds the lock; try again when it finishes.");
            return 1;
        }

        try
        {
            using var scope = services.CreateScope();
            var importer = scope.ServiceProvider.GetRequiredService<JsonImporter>();
            if (articles is not null) await importer.ImportArticlesAsync(articles, ct);
            if (images is not null) await importer.ImportImagesAsync(images, ct);
            await scope.ServiceProvider.GetRequiredService<StoryRebuilder>().RebuildAsync(ct);
            return 0;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IOException)
        {
            Console.Error.WriteLine("Import failed: " + e.Message);
            return 1;
        }
    }
}
