using NestStay.Api.Common;
using NestStay.Infrastructure;

namespace NestStay.Api.Files;

// Puts bytes in the configured provider, or leaves them for the caller to keep in its own row.
// Rows remember where their bytes are, so changing provider never strands older files.
public sealed class FileStore(IServiceProvider services, IFileScanner scanner, ILogger<FileStore> logger)
{
    const int Attempts = 3;
    public const string Root = "tenant-";
    IFileStorage? Provider => services.GetService<IFileStorage>();

    public async Task<(string? Key, byte[] Inline)> Save(int tenantId, string category, byte[] content, string type, CancellationToken cancellationToken)
    {
        if (tenantId <= 0) throw new InvalidOperationException("A stored file must belong to a workspace.");
        bool clean;
        try { clean = await scanner.IsClean(content, cancellationToken); }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("The file scanner did not answer ({Failure})", error.GetType().Name);
            throw ApiException.Unavailable("Files cannot be checked right now. Try again in a few minutes.");
        }
        if (!clean) throw ApiException.Invalid("This file did not pass the safety check. Choose another file.");
        if (Provider is not { } provider) return (null, content);
        // A new name for each attempt, so a late first attempt can never be mistaken for the second.
        for (var attempt = 1; ; attempt++)
        {
            var key = $"{Root}{tenantId}/{category}/{Guid.NewGuid():N}{FileRules.Extension(type)}";
            try { await provider.Save(key, content, type, cancellationToken); return (key, []); }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("A file could not be stored, attempt {Attempt} ({Failure})", attempt, error.GetType().Name);
                await Discard(key);
                if (attempt == Attempts) throw ApiException.Unavailable("The file could not be stored. Try again in a few minutes.");
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken);
            }
        }
    }

    public async Task<byte[]> Read(string? key, byte[] inline, CancellationToken cancellationToken)
    {
        if (key == null) return inline;
        if (Provider is not { } provider) throw ApiException.Unavailable("File storage is not configured.");
        try { return await provider.Read(key, cancellationToken); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(error, "Stored file {Key} could not be read", key);
            throw ApiException.Unavailable("This file is temporarily unavailable.");
        }
    }

    // A bucket's own short-lived address, or null when the bytes must come through the API.
    public string? Link(string? key, string name, string type, TimeSpan life) => key == null ? null : Provider?.Link(key, name, type, life);

    // Called after the database no longer refers to the file. A failure leaves an orphan, never a broken row.
    public async Task Discard(string? key)
    {
        if (key == null || Provider is not { } provider) return;
        try { await provider.Delete(key, CancellationToken.None); }
        catch (Exception error) { logger.LogWarning(error, "Orphaned stored file {Key}", key); }
    }
}
