using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using EveOPreview.X11Capture;

if (!OperatingSystem.IsLinux() || args.Length == 0)
{
    Console.Error.WriteLine("Usage on Linux: Eve-O-Preview.X11Capture wine \"/path/to/EVE-O Preview.exe\"");
    return 1;
}

try
{
    using var capture = new CompositeCapture();
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    byte[] token = RandomNumberGenerator.GetBytes(CaptureProtocol.TokenSize);

    var launch = new ProcessStartInfo(args[0]);
    foreach (string argument in args.Skip(1)) launch.ArgumentList.Add(argument);
    launch.Environment[CaptureProtocol.PortVariable] = ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
    launch.Environment[CaptureProtocol.TokenVariable] = Convert.ToHexString(token);

    using var wine = Process.Start(launch) ?? throw new InvalidOperationException("Could not launch Wine.");
    Console.Error.WriteLine($"X11 thumbnail capture listening for Preview on DISPLAY={Environment.GetEnvironmentVariable("DISPLAY")}.");
    using var stop = new CancellationTokenSource();
    Task serving = Serve(listener, capture, token, stop.Token);
    Task wineExit = wine.WaitForExitAsync();
    if (await Task.WhenAny(serving, wineExit) == serving) await serving;
    stop.Cancel();
    await serving;
    return wine.ExitCode;
}
catch (Exception error) when (error is InvalidOperationException or DllNotFoundException
    or EntryPointNotFoundException or System.ComponentModel.Win32Exception or SocketException)
{
    Console.Error.WriteLine($"X11 capture: {error.Message}");
    return 1;
}

static async Task Serve(TcpListener listener, CompositeCapture capture, byte[] token, CancellationToken stopping)
{
    try
    {
        while (!stopping.IsCancellationRequested)
        {
            using var client = await listener.AcceptTcpClientAsync(stopping);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var request = new byte[CaptureProtocol.RequestSize];
                await stream.ReadExactlyAsync(request, timeout.Token);
                if (!CryptographicOperations.FixedTimeEquals(request.AsSpan(0, token.Length), token)) continue;

                uint window = BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(CaptureProtocol.TokenSize));
                int maxWidth = BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(CaptureProtocol.TokenSize + 4));
                int maxHeight = BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(CaptureProtocol.TokenSize + 6));
                var header = new byte[CaptureProtocol.ResponseSize];
                if (maxWidth == 0 && maxHeight == 0)
                {
                    header[0] = capture.RequestActivation(window) ? (byte)1 : (byte)0;
                    await stream.WriteAsync(header, timeout.Token);
                    continue;
                }

                var frame = capture.TryCapture(window, maxWidth, maxHeight);
                if (frame is { } image)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)image.Width);
                    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), (ushort)image.Height);
                }
                await stream.WriteAsync(header, timeout.Token);
                if (frame is { } captured) await stream.WriteAsync(captured.Pixels, timeout.Token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or SocketException)
            {
                // A view can close or time out while a capture is queued.
            }
        }
    }
    catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
}
