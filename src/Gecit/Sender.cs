using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Gecit;

public static partial class Sender
{
    public static async Task SendAsync(Socket socket, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        while (data.Length > 0) data = data[await socket.SendAsync(data, ct)..];
    }

    public static async Task SendPlanAsync(Socket socket, Part[] plan, CancellationToken ct)
    {
        socket.NoDelay = true; // Nagle parçaları tekrar birleştirmesin
        short normalTtl = socket.Ttl;
        for (int i = 0; i < plan.Length; i++)
        {
            var part = plan[i];
            if (i > 0 && plan[i - 1].Ttl == 0) await Task.Delay(5, ct);
            if (part.Ttl > 0) socket.Ttl = (short)part.Ttl;
            try
            {
                if (part.Fake is not null)
                {
                    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                    await SendFakeAsync(socket, part, ct);
                }
                else if (part.Oob)
                {
                    // Son bayt acil bayttır; içeriğinin önemi yok.
                    byte[] data = [.. part.Data, (byte)'a'];
                    if (await socket.SendAsync(data, SocketFlags.OutOfBand, ct) != data.Length) throw new IOException("OOB gönderilemedi");
                }
                else await SendAsync(socket, part.Data, ct);
            }
            finally { if (part.Ttl > 0) socket.Ttl = normalTtl; }
        }
    }

    /// <summary>
    /// ByeDPI'ın sürücüsüz sahte paket tekniği: TransmitFile veriyi dosya önbelleğinden yollar. İlk gönderim düşük
    /// TTL ile sahte veriyi taşır ve yolda düşer; dosyanın içeriği gerçeğiyle değiştirildiği için TCP'nin yeniden
    /// gönderimi, normal TTL ile gerçek veriyi taşır. Windows en erken ~300 ms sonra yeniden gönderir.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static async Task SendFakeAsync(Socket socket, Part part, CancellationToken ct)
    {
        string path = Path.Combine(Path.GetTempPath(), $"gecit-{Guid.NewGuid():N}.tmp");
        var file = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite, FileOptions.DeleteOnClose);
        var done = new ManualResetEvent(false);
        nint overlapped = 0;
        try
        {
            RandomAccess.Write(file, part.Fake!, 0);
            overlapped = StartTransmit(socket, file, part.Fake!.Length, done);
            await Task.Delay(20, ct); // sahte paket kesin çıksın
            RandomAccess.Write(file, part.Data, 0);
        }
        finally
        {
            // Yeniden gönderim bitene kadar dosya ve OVERLAPPED yaşamalı.
            _ = Task.Delay(TimeSpan.FromSeconds(20), CancellationToken.None).ContinueWith(_ =>
            {
                if (overlapped != 0 && !done.WaitOne(0)) return; // hâlâ sürüyor: serbest bırakmak güvenli değil
                file.Dispose();
                done.Dispose();
                Marshal.FreeHGlobal(overlapped);
            }, TaskScheduler.Default);
        }
    }

    [SupportedOSPlatform("windows")]
    private static unsafe nint StartTransmit(Socket socket, SafeFileHandle file, int length, ManualResetEvent done)
    {
        const uint WriteBehind = 0x04, UseKernelApc = 0x20;
        nint memory = Marshal.AllocHGlobal(sizeof(NativeOverlapped));
        // Olay tutamacının alt biti 1 ise tamamlanma bildirimi .NET'in IOCP kuyruğuna düşmez.
        *(NativeOverlapped*)memory = new NativeOverlapped { EventHandle = done.SafeWaitHandle.DangerousGetHandle() | 1 };
        if (!TransmitFile(socket.SafeHandle, file, (uint)length, (uint)length, memory, 0, UseKernelApc | WriteBehind))
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != 997) // ERROR_IO_PENDING
            {
                Marshal.FreeHGlobal(memory);
                throw new IOException("TransmitFile: " + new Win32Exception(error).Message);
            }
        }
        return memory;
    }

    [LibraryImport("mswsock.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TransmitFile(SafeSocketHandle socket, SafeFileHandle file, uint bytesToWrite,
        uint bytesPerSend, nint overlapped, nint buffers, uint flags);
}
