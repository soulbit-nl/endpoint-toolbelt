using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// A test collection that never runs beside another: its tests limit the process's thread pool.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ThreadPoolAlone
{
    /// <summary>The collection's name, as the test classes refer to it.</summary>
    public const string Name = "The thread pool alone";
}

/// <summary>
/// The bare CONNECT to the proxy still reads the proxy's answer while every completion thread of
/// the process's pool is busy, as it can be while the app does other work.
/// </summary>
[Collection(ThreadPoolAlone.Name)]
public class ProxyConnectBusyPoolTests
{
    [Fact]
    public void The_bare_CONNECT_reads_the_proxy_s_answer_while_every_completion_thread_is_busy()
    {
        var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var port = ((IPEndPoint)proxy.LocalEndpoint).Port;
        new Thread(() => AnswerEveryConnection(proxy, "HTTP/1.1 307 Test\r\nContent-Length: 0\r\n\r\n")) { IsBackground = true, Name = "loopback proxy" }.Start();

        ThreadPool.GetMinThreads(out _, out var completionThreads);
        ThreadPool.GetMaxThreads(out var maxWorkers, out var maxCompletion);
        var sink = new TcpListener(IPAddress.Loopback, 0);
        var held = new List<IDisposable>();
        using var release = new ManualResetEventSlim();
        try
        {
            // No more completion threads than the pool starts with, each one held by a callback that waits.
            Assert.True(ThreadPool.SetMaxThreads(maxWorkers, completionThreads));
            sink.Start();
            var sinkPort = ((IPEndPoint)sink.LocalEndpoint).Port;
            for (var i = 0; i < completionThreads + 4; i++)
            {
                var sender = new TcpClient();
                held.Add(sender);
                sender.Connect(IPAddress.Loopback, sinkPort);
                var receiver = sink.AcceptTcpClient();
                held.Add(receiver);
                receiver.Client.BeginReceive(new byte[1], 0, 1, SocketFlags.None, _ => release.Wait(), null);
                sender.GetStream().WriteByte(1);
            }
            Thread.Sleep(300);

            var watch = Stopwatch.StartNew();
            var status = SystemProxyRoutes.ConnectStatus(new Uri("http://127.0.0.1:" + port), "manage.microsoft.com", 4000);

            Assert.Equal(307, status);
            Assert.True(watch.ElapsedMilliseconds < 3000, "took " + watch.ElapsedMilliseconds + " ms");
        }
        finally
        {
            release.Set();
            Thread.Sleep(200);
            ThreadPool.SetMaxThreads(maxWorkers, maxCompletion);
            foreach (var item in held) { item.Dispose(); }
            sink.Stop();
            proxy.Stop();
        }
    }

    [Fact]
    public void The_bare_CONNECT_to_a_port_nobody_listens_on_gives_no_status()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        Assert.Null(SystemProxyRoutes.ConnectStatus(new Uri("http://127.0.0.1:" + port), "manage.microsoft.com", 4000));
    }

    private static void AnswerEveryConnection(TcpListener listener, string answer)
    {
        try
        {
            while (true)
            {
                var client = listener.AcceptTcpClient();
                new Thread(() =>
                {
                    try
                    {
                        using (client)
                        {
                            var stream = client.GetStream();
                            stream.ReadTimeout = 5000;
                            var buffer = new byte[1024];
                            if (stream.Read(buffer, 0, buffer.Length) > 0)
                            {
                                var bytes = Encoding.ASCII.GetBytes(answer);
                                stream.Write(bytes, 0, bytes.Length);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is SocketException or System.IO.IOException or ObjectDisposedException) { }
                }) { IsBackground = true, Name = "loopback connection" }.Start();
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { }
    }
}
