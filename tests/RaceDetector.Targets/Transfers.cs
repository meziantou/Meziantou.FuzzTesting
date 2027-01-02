using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace RaceDetector.Targets;

/// <summary>Threads that are only ordered by the data that they send to each other through the system.</summary>
internal static class Transfers
{
    private sealed class Data
    {
        public int Value;
    }

    /// <summary>The two ends of a connection.</summary>
    private sealed class Connection : IDisposable
    {
        public required Socket Client { get; init; }
        public required Socket Server { get; init; }

        public static Connection Tcp(AddressFamily family = AddressFamily.InterNetwork)
        {
            var address = family == AddressFamily.InterNetwork ? IPAddress.Loopback : IPAddress.IPv6Loopback;
            return Create(family, ProtocolType.Tcp, new IPEndPoint(address, 0));
        }

        public static Connection Create(AddressFamily family, ProtocolType protocol, EndPoint address)
        {
            using var listener = new Socket(family, SocketType.Stream, protocol);
            listener.Bind(address);
            listener.Listen();
            var client = new Socket(family, SocketType.Stream, protocol);
            client.Connect(listener.LocalEndPoint!);
            return new Connection { Client = client, Server = listener.Accept() };
        }

        public void Dispose()
        {
            Client.Dispose();
            Server.Dispose();
        }
    }

    public static async Task<int> Ordered(string? scenario)
    {
        var data = new Data();
        switch (scenario)
        {
            case "Socket":
                using (var connection = Connection.Tcp())
                {
                    SendThenReceive(data, () => connection.Client.Send([1]), () => connection.Server.Receive(new byte[1]));
                }

                break;

            case "SocketOfIPv6":
                using (var connection = Connection.Tcp(AddressFamily.InterNetworkV6))
                {
                    SendThenReceive(data, () => connection.Client.Send([1]), () => connection.Server.Receive(new byte[1]));
                }

                break;

            case "SocketReply":
                using (var connection = Connection.Tcp())
                {
                    SendThenReceive(data, () => connection.Server.Send(new byte[] { 1 }, SocketFlags.None), () => connection.Client.Receive(new byte[1].AsSpan()));
                }

                break;

            case "SocketWithBuffers":
                using (var connection = Connection.Tcp())
                {
                    SendThenReceive(
                        data,
                        () => connection.Client.Send([new ArraySegment<byte>([1]), new ArraySegment<byte>([2])]),
                        () => connection.Server.Receive([new ArraySegment<byte>(new byte[1]), new ArraySegment<byte>(new byte[1])]));
                }

                break;

            case "SocketAsync":
                using (var connection = Connection.Tcp())
                {
                    await SendThenReceiveAsync(
                        data,
                        async () => await connection.Client.SendAsync(new byte[] { 1 }),
                        async () => await connection.Server.ReceiveAsync(new byte[1]));
                }

                break;

            case "SocketAsyncWithBuffers":
                using (var connection = Connection.Tcp())
                {
                    await SendThenReceiveAsync(
                        data,
                        async () => await connection.Client.SendAsync([new ArraySegment<byte>([1])]),
                        async () => await connection.Server.ReceiveAsync([new ArraySegment<byte>(new byte[1])]));
                }

                break;

            case "NetworkStream":
                using (var connection = Connection.Tcp())
                {
                    using var client = new NetworkStream(connection.Client);
                    using var server = new NetworkStream(connection.Server);
                    await SendThenReceiveAsync(
                        data,
                        async () => await client.WriteAsync(new byte[] { 1 }),
                        async () => await server.ReadExactlyAsync(new byte[1]));
                }

                break;

            case "SendFile":
                using (var connection = Connection.Tcp())
                {
                    SendThenReceive(
                        data,
                        () => connection.Client.SendFile(typeof(Transfers).Assembly.Location),
                        () => connection.Server.Receive(new byte[1]));
                }

                break;

            case "Shutdown":
                using (var connection = Connection.Tcp())
                {
                    SendThenReceive(data, () => connection.Client.Shutdown(SocketShutdown.Send), () => connection.Server.Receive(new byte[1]));
                }

                break;

            case "Close":
                using (var connection = Connection.Tcp())
                {
                    SendThenReceive(data, () => connection.Client.Dispose(), () => connection.Server.Receive(new byte[1]));
                }

                break;

            case "ReceiveAfterTheEnd":
                // Once both directions are closed, some systems forget the address of the other end
                using (var connection = Connection.Tcp())
                {
                    connection.Client.Send([1]);
                    connection.Server.Receive(new byte[1]);
                    connection.Client.Shutdown(SocketShutdown.Send);
                    SendThenReceive(
                        data,
                        () =>
                        {
                            connection.Server.Send([1]);
                            connection.Server.Dispose();
                        },
                        () => connection.Client.Receive(new byte[1]),
                        delay: 50);
                }

                break;

            case "Collection":
                // The sockets move in memory between the two messages
                using (var connection = Connection.Tcp())
                {
                    SendThenReceive(data, () => connection.Client.Send([1]), () => connection.Server.Receive(new byte[1]));
                    GC.Collect();
                    SendThenReceive(new Data(), () => connection.Client.Send([1]), () => connection.Server.Receive(new byte[1]));
                }

                break;

            case "UnixSocket":
                var path = Path.Combine(Path.GetTempPath(), $"race-{Guid.NewGuid():N}");
                try
                {
                    using var connection = Connection.Create(AddressFamily.Unix, ProtocolType.Unspecified, new UnixDomainSocketEndPoint(path));
                    SendThenReceive(data, () => connection.Client.Send([1]), () => connection.Server.Receive(new byte[1]));
                    SendThenReceive(new Data(), () => connection.Server.Send([1]), () => connection.Client.Receive(new byte[1]));
                }
                finally
                {
                    File.Delete(path);
                }

                break;

            case "Datagram":
                using (var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                {
                    using var sender = new UdpClient();
                    var address = (IPEndPoint)receiver.Client.LocalEndPoint!;
                    await SendThenReceiveAsync(
                        data,
                        async () => await sender.SendAsync(new byte[] { 1 }, address),
                        async () => await receiver.ReceiveAsync());
                }

                break;

            case "ConnectedDatagram":
                using (var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                {
                    using var sender = new UdpClient();
                    sender.Connect((IPEndPoint)receiver.Client.LocalEndPoint!);
                    IPEndPoint? from = null;
                    SendThenReceive(data, () => sender.Send([1]), () => receiver.Receive(ref from));
                }

                break;

            case "HttpClient":
                await CallServer(data);
                break;

            case "AnonymousPipe":
                using (var server = new AnonymousPipeServerStream(PipeDirection.Out))
                {
                    using var client = new AnonymousPipeClientStream(PipeDirection.In, server.ClientSafePipeHandle);
                    SendThenReceive(data, () => server.WriteByte(1), () => client.ReadByte());
                }

                break;

            case "NamedPipe":
            case "NamedPipeAsync":
                var name = $"race-{Guid.NewGuid():N}";
                var options = scenario == "NamedPipe" ? PipeOptions.None : PipeOptions.Asynchronous;
                using (var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, options))
                {
                    using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, options);
                    client.Connect();
                    server.WaitForConnection();
                    if (scenario == "NamedPipe")
                    {
                        SendThenReceive(data, () => client.WriteByte(1), () => server.ReadByte());
                    }
                    else
                    {
                        await SendThenReceiveAsync(
                            data,
                            async () => await client.WriteAsync(new byte[] { 1 }),
                            async () => await server.ReadExactlyAsync(new byte[1]));
                    }
                }

                break;

            case "File":
            case "FileAsync":
                var file = Path.Combine(Path.GetTempPath(), $"race-{Guid.NewGuid():N}");
                var fileOptions = scenario == "File" ? FileOptions.None : FileOptions.Asynchronous;
                try
                {
                    using var writer = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 0, fileOptions);
                    using var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 0, fileOptions);
                    if (scenario == "File")
                    {
                        SendThenReceive(data, () => writer.WriteByte(1), () => WaitForContent(reader));
                    }
                    else
                    {
                        await SendThenReceiveAsync(
                            data,
                            async () => await writer.WriteAsync(new byte[] { 1 }),
                            async () =>
                            {
                                while (await reader.ReadAsync(new byte[1]) == 0)
                                {
                                    await Task.Yield();
                                }
                            });
                    }
                }
                finally
                {
                    File.Delete(file);
                }

                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    public static async Task<int> Racy(string? scenario)
    {
        var data = new Data();
        switch (scenario)
        {
            case "ChangeAfterSend":
                // The change is not finished when the other thread receives the data
                using (var connection = Connection.Tcp())
                {
                    Unordered.Run(
                        () =>
                        {
                            connection.Client.Send([1]);
                            data.Value++;
                        },
                        () =>
                        {
                            connection.Server.Receive(new byte[1]);
                            data.Value++;
                        });
                }

                break;

            case "OtherDirection":
                // The message that the second thread receives comes from the other end, and not from the first thread
                using (var connection = Connection.Tcp())
                {
                    connection.Server.Send([1]);
                    Unordered.Run(
                        () =>
                        {
                            data.Value++;
                            connection.Client.Send([1]);
                        },
                        () =>
                        {
                            connection.Client.Receive(new byte[1]);
                            data.Value++;
                        });
                }

                break;

            case "TwoConnections":
                using (var first = Connection.Tcp())
                {
                    using var second = Connection.Tcp();
                    second.Client.Send([1]);
                    Unordered.Run(
                        () =>
                        {
                            data.Value++;
                            first.Client.Send([1]);
                        },
                        () =>
                        {
                            second.Server.Receive(new byte[1]);
                            data.Value++;
                        });
                }

                break;

            case "TwoRequests":
                // Two clients that don't know each other, and a server that handles both of their requests
                await CallServerTwice(data, useHttp: false);
                break;

            case "TwoHttpRequests":
                await CallServerTwice(data, useHttp: true);
                break;

            case "SameLog":
                // Two threads that write to the same file don't learn anything about each other
                var log = Path.Combine(Path.GetTempPath(), $"race-{Guid.NewGuid():N}");
                try
                {
                    using var stream = new FileStream(log, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 0);
                    void Log()
                    {
                        stream.WriteByte(1);
                        data.Value++;
                        stream.WriteByte(1);
                    }

                    Unordered.Run(Log, Log);
                }
                finally
                {
                    File.Delete(log);
                }

                break;

            case "TwoFiles":
                var written = Path.Combine(Path.GetTempPath(), $"race-{Guid.NewGuid():N}");
                try
                {
                    Unordered.Run(
                        () =>
                        {
                            data.Value++;
                            File.WriteAllText(written, "1");
                        },
                        () =>
                        {
                            File.ReadAllText(Path.ChangeExtension(typeof(Transfers).Assembly.Location, ".runtimeconfig.json"));
                            data.Value++;
                        });
                }
                finally
                {
                    File.Delete(written);
                }

                break;

            default:
                throw new ArgumentException("Unknown scenario", nameof(scenario));
        }

        return 0;
    }

    private static void WaitForContent(FileStream reader)
    {
        while (reader.ReadByte() < 0)
        {
            Thread.Sleep(1);
        }
    }

    /// <summary>Changes the data in two threads that only share what they send.</summary>
    private static void SendThenReceive(Data data, Action send, Action receive, int delay = 0)
    {
        using var finished = new Unordered();
        ThreadPool.UnsafeQueueUserWorkItem(
            _ =>
            {
                Thread.Sleep(delay);
                receive();
                data.Value++;
                finished.Signal();
            },
            state: null);
        ThreadPool.UnsafeQueueUserWorkItem(
            _ =>
            {
                data.Value++;
                send();
            },
            state: null);
        finished.Wait();
    }

    private static async Task SendThenReceiveAsync(Data data, Func<Task> send, Func<Task> receive)
    {
        var receiver = Task.Run(async () =>
        {
            await receive();
            data.Value++;
        });
        var sender = Task.Run(async () =>
        {
            // The other task has the time to wait for the data
            await Task.Delay(20);
            data.Value++;
            await send();
        });
        await receiver;
        await sender;
    }

    /// <summary>A server that answers to each connection in its own task, and only reads the end of the request.</summary>
    private static async Task Serve(Socket listener, int count, Action handle)
    {
        var answers = new List<Task>();
        for (var i = 0; i < count; i++)
        {
            var socket = await listener.AcceptAsync();
            answers.Add(Task.Run(async () =>
            {
                using var stream = new NetworkStream(socket, ownsSocket: true);
                using var reader = new StreamReader(stream);
                while (await reader.ReadLineAsync() is { Length: > 0 })
                {
                }

                handle();
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
            }));
        }

        await Task.WhenAll(answers);
    }

    private static Socket Listen()
    {
        var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen();
        return listener;
    }

    private static async Task CallServer(Data data)
    {
        using var listener = Listen();
        var server = Serve(listener, count: 1, () => data.Value++);
        using (var client = new HttpClient())
        {
            data.Value++;
            using var response = await client.GetAsync(new Uri($"http://{listener.LocalEndPoint}/"));
            data.Value++;
        }

        await server;
    }

    private static async Task CallServerTwice(Data data, bool useHttp)
    {
        using var listener = Listen();
        var address = (IPEndPoint)listener.LocalEndPoint!;
        var server = Serve(listener, count: 2, () => data.Value++);
        using var finished = new Unordered();
        for (var i = 0; i < 2; i++)
        {
            // The second request starts when the first one is finished, but the detector doesn't know it
            new Thread(() =>
            {
                if (useHttp)
                {
                    using var client = new HttpClient();
                    client.GetAsync(new Uri($"http://{address}/")).GetAwaiter().GetResult().Dispose();
                }
                else
                {
                    using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    client.Connect(address);
                    client.Send(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\n\r\n"));
                    client.Receive(new byte[100]);
                }

                finished.Signal();
            }).Start();
            finished.Wait(i + 1);
        }

        await server;
    }
}
