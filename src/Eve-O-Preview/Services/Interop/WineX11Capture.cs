using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using EveOPreview.Preview;
using EveOPreview.X11Capture;

namespace EveOPreview.Services.Interop;

internal static class WineX11Capture
{
    private static readonly (int Port, byte[] Token)? Endpoint = ReadEndpoint();
    internal static bool IsEnabled => Endpoint.HasValue;

    private static (int Port, byte[] Token)? ReadEndpoint()
    {
        var tokenText = Environment.GetEnvironmentVariable(CaptureProtocol.TokenVariable);
        if (!ushort.TryParse(Environment.GetEnvironmentVariable(CaptureProtocol.PortVariable), out var port)
            || port == 0 || tokenText?.Length != CaptureProtocol.TokenSize * 2) return null;
        try { return (port, Convert.FromHexString(tokenText)); }
        catch (FormatException) { return null; }
    }

    [DllImport("user32.dll", EntryPoint = "GetPropW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetProperty(nint window, string name);

    internal static uint GetSourceWindow(nint source) => source == 0 || User32NativeMethods.IsIconic(source) ? 0 : GetWindowId(source);

    internal static uint GetWindowId(nint source) => source == 0 ? 0
        : unchecked((uint)GetProperty(source, "__wine_x11_whole_window").ToInt64());

    internal static async Task<Frame?> CaptureAsync(uint window, PreviewRect bounds, CancellationToken stopping)
    {
        if (Endpoint is not { } endpoint || window == 0 || bounds.Width < 1 || bounds.Height < 1) return null;
        int maxWidth = Math.Min(bounds.Width, CaptureProtocol.MaxDimension);
        int maxHeight = Math.Min(bounds.Height, CaptureProtocol.MaxDimension);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        var token = timeout.Token;
        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            var header = await RequestAsync(client, endpoint, window, maxWidth, maxHeight, token).ConfigureAwait(false);
            int width = BinaryPrimitives.ReadUInt16LittleEndian(header);
            int height = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
            if (width < 1 || width > maxWidth || height < 1 || height > maxHeight) return null;
            var pixels = new byte[width * height * CaptureProtocol.BytesPerPixel];
            await client.GetStream().ReadExactlyAsync(pixels, token).ConfigureAwait(false);
            return new Frame(width, height, pixels);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or SocketException)
        {
            return null;
        }
    }

    internal static async Task<bool> RequestActivationAsync(uint window, CancellationToken stopping)
    {
        if (Endpoint is not { } endpoint || window == 0) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(350));
        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            var header = await RequestAsync(client, endpoint, window, 0, 0, timeout.Token).ConfigureAwait(false);
            return header[0] == 1;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or SocketException)
        {
            return false;
        }
    }

    private static async Task<byte[]> RequestAsync(TcpClient client, (int Port, byte[] Token) endpoint,
        uint window, int width, int height, CancellationToken token)
    {
        await client.ConnectAsync(IPAddress.Loopback, endpoint.Port, token).ConfigureAwait(false);
        var stream = client.GetStream();
        var request = new byte[CaptureProtocol.RequestSize];
        endpoint.Token.CopyTo(request, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(CaptureProtocol.TokenSize), window);
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(CaptureProtocol.TokenSize + 4), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(CaptureProtocol.TokenSize + 6), (ushort)height);
        await stream.WriteAsync(request, token).ConfigureAwait(false);
        var header = new byte[CaptureProtocol.ResponseSize];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        return header;
    }

    internal readonly record struct Frame(int Width, int Height, byte[] Pixels)
    {
        internal unsafe Bitmap ToBitmap()
        {
            fixed (byte* data = Pixels)
                return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, (nint)data,
                    new PixelSize(Width, Height), new Vector(96, 96), Width * CaptureProtocol.BytesPerPixel);
        }
    }
}
