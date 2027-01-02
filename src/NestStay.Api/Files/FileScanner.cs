using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace NestStay.Api.Files;

// Looks inside an upload before it is stored. Another scanner is another implementation of this.
public interface IFileScanner
{
    bool Configured { get; }
    // False when something harmful was found. Throws when the scanner could not answer, and the upload is then refused.
    Task<bool> IsClean(byte[] content, CancellationToken cancellationToken);
}

// Files are still limited by size and checked against their declared type.
public sealed class NoScanner : IFileScanner
{
    public bool Configured => false;
    public Task<bool> IsClean(byte[] content, CancellationToken cancellationToken) => Task.FromResult(true);
}

// ClamAV's INSTREAM command, on a server the property runs itself. Nothing is sent to a third party.
public sealed class ClamAvScanner(string host, int port) : IFileScanner
{
    public bool Configured => true;

    public async Task<bool> IsClean(byte[] content, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var client = new TcpClient();
        await client.ConnectAsync(host, port, limit.Token);
        await using var stream = client.GetStream();
        await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), limit.Token);
        var size = new byte[4];
        foreach (var part in content.Chunk(64 * 1024))
        {
            BinaryPrimitives.WriteInt32BigEndian(size, part.Length);
            await stream.WriteAsync(size, limit.Token);
            await stream.WriteAsync(part, limit.Token);
        }
        await stream.WriteAsync(new byte[4], limit.Token);
        using var reader = new StreamReader(stream, Encoding.ASCII);
        var answer = (await reader.ReadToEndAsync(limit.Token)).Trim('\0', '\n', ' ');
        return answer.EndsWith(" OK") || (answer.EndsWith(" FOUND") ? false : throw new InvalidOperationException("The file scanner gave no result."));
    }
}
