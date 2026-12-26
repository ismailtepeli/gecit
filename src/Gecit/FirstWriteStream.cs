using System.Net.Sockets;

namespace Gecit;

/// <summary>SslStream'in ilk yazdığı ClientHello'yu verilen yöntemle gönderir; sonrasını olduğu gibi geçirir.</summary>
public sealed class FirstWriteStream(Socket socket, Strategy strategy) : NetworkStream(socket, ownsSocket: true)
{
    private bool _done;

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        if (!_done)
        {
            _done = true;
            if (ClientHello.FromSingleRecord(buffer.Span) is { } hello)
            {
                await Sender.SendPlanAsync(Socket, strategy.Plan(hello) ?? throw new NotSupportedException("uygulanamaz"), ct);
                return;
            }
        }
        await base.WriteAsync(buffer, ct);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
        WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
}
