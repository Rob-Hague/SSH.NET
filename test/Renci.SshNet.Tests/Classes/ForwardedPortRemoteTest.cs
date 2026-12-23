#nullable enable
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Renci.SshNet.Common;
using Renci.SshNet.Messages.Connection;
using Renci.SshNet.Tests.TestServer;

#if !NET
using System.IO;
#endif

namespace Renci.SshNet.Tests.Classes
{
    /// <summary>
    /// A remote forwarded port asks the server to listen, and forwards each connection the server accepts, which
    /// arrives on a <c>forwarded-tcpip</c> channel, to the port's host. Here the host is a listening socket, and
    /// the connection the server has accepted is whatever the test does with the channel.
    /// </summary>
    [TestClass]
    public class ForwardedPortRemoteTest : ForwardedPortTestBase
    {
        [TestMethod]
        [Timeout(10_000)]
        public async Task Connection_IsForwardedToTheHost()
        {
            StartServer();

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            using var host = new Socket(SocketType.Stream, ProtocolType.Tcp);
            host.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            host.Listen(1);

            using var port = new ForwardedPortRemote("127.0.0.1", 8080, "127.0.0.1", (uint)((IPEndPoint)host.LocalEndPoint!).Port);

            var exceptions = new ConcurrentQueue<Exception>();
            port.Exception += (_, e) => exceptions.Enqueue(e.Exception);

            var closingCount = 0;
            port.Closing += (_, _) => Interlocked.Increment(ref closingCount);

            var requests = new ConcurrentQueue<PortForwardEventArgs>();
            port.RequestReceived += (_, e) => requests.Enqueue(e);

            client.AddForwardedPort(port);
            port.Start();

            Assert.IsTrue(port.IsStarted);
            Assert.AreEqual(8080u, port.BoundPort);

            var forward = Server.ReceivedMessages.OfType<GlobalRequest>().Single();
            Assert.AreEqual("tcpip-forward", forward.RequestName);
            Assert.AreEqual("127.0.0.1", forward.AddressToBind);
            Assert.AreEqual(8080u, forward.PortToBind);

            var channel = await Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8080, "10.0.0.1", 4321));
            Assert.IsNotNull(channel);

            using var connection = new NetworkStream(host.Accept(), ownsSocket: true) { ReadTimeout = 5000 };

            await channel.SendDataAsync("hello"u8.ToArray());

            var toHost = new byte[5];
            connection.ReadExactly(toHost, 0, toHost.Length);
            Assert.AreEqual("hello", Encoding.ASCII.GetString(toHost));

            connection.Write("world"u8.ToArray(), 0, 5);

            var toServer = new byte[5];
            channel.Data.ReadExactly(toServer, 0, toServer.Length);
            Assert.AreEqual("world", Encoding.ASCII.GetString(toServer));

            var request = requests.Single();
            Assert.AreEqual("10.0.0.1", request.OriginatorHost);
            Assert.AreEqual(4321u, request.OriginatorPort);
            Assert.AreEqual(0, closingCount);
            Assert.IsEmpty(exceptions);
        }

        [TestMethod]
        [Timeout(10_000)]
        public void Start_WithPortZero_BindsToThePortTheServerPicks()
        {
            StartServer(handleGlobalRequest: request => Server.SendAsync(request is { RequestName: "tcpip-forward", PortToBind: 0 }
                ? new RequestSuccessMessage(2222)
                : new RequestSuccessMessage()));

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            using var port = new ForwardedPortRemote("127.0.0.1", 0, "10.0.0.1", 80);
            client.AddForwardedPort(port);
            port.Start();

            Assert.AreEqual(2222u, port.BoundPort);

            port.Stop();

            var requests = Server.ReceivedMessages.OfType<GlobalRequest>().ToArray();
            Assert.HasCount(2, requests);
            Assert.AreEqual("tcpip-forward", requests[0].RequestName);
            Assert.AreEqual(0u, requests[0].PortToBind);
            Assert.AreEqual("cancel-tcpip-forward", requests[1].RequestName);
            Assert.AreEqual("127.0.0.1", requests[1].AddressToBind);
            Assert.AreEqual(2222u, requests[1].PortToBind);
        }

        [TestMethod]
        [Timeout(10_000)]
        public void Start_ServerRefuses_Throws()
        {
            StartServer(handleGlobalRequest: _ => Server.SendAsync(new RequestFailureMessage()));

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            using var port = new ForwardedPortRemote("127.0.0.1", 8080, "10.0.0.1", 80);
            client.AddForwardedPort(port);

            var exception = Assert.ThrowsExactly<SshException>(port.Start);

            Assert.AreEqual("Port forwarding for '10.0.0.1' port '80' failed to start.", exception.Message);
            Assert.IsFalse(port.IsStarted);
        }

        [TestMethod]
        [Timeout(10_000)]
        public async Task Start_AfterStop_ForwardsConnectionsAgain()
        {
            StartServer();

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            using var host = new Socket(SocketType.Stream, ProtocolType.Tcp);
            host.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            host.Listen(1);

            using var port = new ForwardedPortRemote("127.0.0.1", 8080, "127.0.0.1", (uint)((IPEndPoint)host.LocalEndPoint!).Port);
            client.AddForwardedPort(port);
            port.Start();
            port.Stop();
            port.Start();

            Assert.IsTrue(port.IsStarted);

            var channel = await Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8080, "10.0.0.1", 4321));
            Assert.IsNotNull(channel);

            using var connection = new NetworkStream(host.Accept(), ownsSocket: true) { ReadTimeout = 5000 };

            await channel.SendDataAsync("hello"u8.ToArray());

            var toHost = new byte[5];
            connection.ReadExactly(toHost, 0, toHost.Length);
            Assert.AreEqual("hello", Encoding.ASCII.GetString(toHost));
        }

        [TestMethod]
        [Timeout(10_000)]
        public async Task ChannelsOpenedOtherThanWhatWasRegistered()
        {
            StartServer();

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            using var host = new Socket(SocketType.Stream, ProtocolType.Tcp);
            host.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            host.Listen(1);

            using var port = new ForwardedPortRemote("127.0.0.1", 8080, "127.0.0.1", (uint)((IPEndPoint)host.LocalEndPoint!).Port);

            var exceptions = new ConcurrentQueue<Exception>();
            port.Exception += (_, e) => exceptions.Enqueue(e.Exception);

            var requests = new ConcurrentQueue<PortForwardEventArgs>();
            port.RequestReceived += (_, e) => requests.Enqueue(e);

            client.AddForwardedPort(port);
            port.Start();

            var channelOpenDifferentPortTask = Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8081, "10.0.0.1", 1));
            var channelOpenDifferentAddressTask = Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.2", 8080, "10.0.0.1", 2));
            var channelOpenDifferentTypeTask = Server.OpenChannelAsync(new DirectTcpipChannelInfo("127.0.0.1", 8080, "10.0.0.1", 3));

            Assert.IsNotNull(await Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8080, "10.0.0.1", 4)));
            using var connection = host.Accept();

            // TODO the library should be sending SSH_MSG_CHANNEL_OPEN_FAILURE for these rather than ignoring. 
            Assert.IsFalse(channelOpenDifferentPortTask.IsCompleted); // Assert.IsNull(await channelOpenDifferentPortTask)
            Assert.IsFalse(channelOpenDifferentAddressTask.IsCompleted);
            Assert.IsFalse(channelOpenDifferentTypeTask.IsCompleted);

            Assert.AreEqual(4, (int)requests.Single().OriginatorPort);
            Assert.IsEmpty(exceptions);
        }

        /// <summary>
        /// As <see cref="ChannelsOpenedOtherThanWhatWasRegistered"/>, for channels whose port is not started.
        /// </summary>
        [TestMethod]
        [Timeout(10_000)]
        public async Task ChannelsForPortsThatAreNotStarted()
        {
            StartServer();

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            using var host = new Socket(SocketType.Stream, ProtocolType.Tcp);
            host.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            host.Listen(1);
            var hostPort = (uint)((IPEndPoint)host.LocalEndPoint!).Port;

            using var started = new ForwardedPortRemote("127.0.0.1", 8080, "127.0.0.1", hostPort);
            using var neverStarted = new ForwardedPortRemote("127.0.0.1", 8081, "127.0.0.1", hostPort);
            using var stopped = new ForwardedPortRemote("127.0.0.1", 8082, "127.0.0.1", hostPort);
            using var disposed = new ForwardedPortRemote("127.0.0.1", 8083, "127.0.0.1", hostPort);

            var exceptions = new ConcurrentQueue<Exception>();
            var requests = new ConcurrentQueue<PortForwardEventArgs>();

            foreach (var port in new[] { started, neverStarted, stopped, disposed })
            {
                port.Exception += (_, e) => exceptions.Enqueue(e.Exception);
                port.RequestReceived += (_, e) => requests.Enqueue(e);
                client.AddForwardedPort(port);
            }

            started.Start();
            stopped.Start();
            stopped.Stop();
            disposed.Start();
            disposed.Dispose();

            var channelOpenNeverStartedTask = Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8081, "10.0.0.1", 1));
            var channelOpenStoppedTask = Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8082, "10.0.0.1", 2));
            var channelOpenDisposedTask = Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8083, "10.0.0.1", 3));

            Assert.IsNotNull(await Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8080, "10.0.0.1", 4)));
            using var connection = host.Accept();

            // TODO the library should be sending SSH_MSG_CHANNEL_OPEN_FAILURE for these rather than ignoring. 
            Assert.IsFalse(channelOpenNeverStartedTask.IsCompleted);
            Assert.IsFalse(channelOpenStoppedTask.IsCompleted);
            Assert.IsFalse(channelOpenDisposedTask.IsCompleted);

            Assert.AreEqual(4, (int)requests.Single().OriginatorPort);
            Assert.IsEmpty(exceptions);
        }

        [TestMethod]
        [Timeout(10_000)]
        public void HostRefusesTheConnection_RaisesException()
        {
            StartServer();

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            // Bound but not listening, so nothing else can take the port.
            using var host = new Socket(SocketType.Stream, ProtocolType.Tcp);
            host.Bind(new IPEndPoint(IPAddress.Loopback, 0));

            using var port = new ForwardedPortRemote("127.0.0.1", 8080, "127.0.0.1", (uint)((IPEndPoint)host.LocalEndPoint!).Port);

            var exceptions = new BlockingCollection<Exception>();
            port.Exception += (_, e) => exceptions.Add(e.Exception);

            client.AddForwardedPort(port);
            port.Start();

            Task<ServerChannel?> channelOpenTask = Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8080, "10.0.0.1", 4321));

            // TODO the library should be sending SSH_MSG_CHANNEL_OPEN_FAILURE
            //Assert.IsNull(await channelOpenTask)
            Assert.IsTrue(exceptions.TryTake(out var exception, TimeSpan.FromSeconds(5)));
            Assert.AreEqual(SocketError.ConnectionRefused, Assert.IsInstanceOfType<SocketException>(exception).SocketErrorCode);
            Assert.IsTrue(port.IsStarted);
        }

        [TestMethod]
        [Timeout(10_000)]
        public async Task HostClosesTheConnection_ClosesTheChannel()
        {
            StartServer();

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            using var host = new Socket(SocketType.Stream, ProtocolType.Tcp);
            host.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            host.Listen(1);

            using var port = new ForwardedPortRemote("127.0.0.1", 8080, "127.0.0.1", (uint)((IPEndPoint)host.LocalEndPoint!).Port);

            var exceptions = new ConcurrentQueue<Exception>();
            port.Exception += (_, e) => exceptions.Enqueue(e.Exception);

            client.AddForwardedPort(port);
            port.Start();

            var channel = await Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8080, "10.0.0.1", 4321));
            Assert.IsNotNull(channel);

            using (var connection = new NetworkStream(host.Accept(), ownsSocket: true))
            {
                connection.Write("bye"u8.ToArray(), 0, 3);
            }

            var toServer = new byte[3];
            channel.Data.ReadExactly(toServer, 0, toServer.Length);

            Assert.AreEqual("bye", Encoding.ASCII.GetString(toServer));
            Assert.AreEqual(-1, channel.Data.ReadByte());
            Assert.IsTrue(SpinWait.SpinUntil(() => Server.ReceivedMessages.OfType<ChannelCloseMessage>().Any(), TimeSpan.FromSeconds(5)));
            Assert.IsNotEmpty(Server.ReceivedMessages.OfType<ChannelEofMessage>());
            Assert.IsTrue(port.IsStarted);
            Assert.IsEmpty(exceptions);
        }

        [TestMethod]
        [Timeout(10_000)]
        public async Task ServerClosesTheChannel_ClosesTheConnection()
        {
            StartServer();

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            using var host = new Socket(SocketType.Stream, ProtocolType.Tcp);
            host.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            host.Listen(1);

            using var port = new ForwardedPortRemote("127.0.0.1", 8080, "127.0.0.1", (uint)((IPEndPoint)host.LocalEndPoint!).Port);

            var exceptions = new ConcurrentQueue<Exception>();
            port.Exception += (_, e) => exceptions.Enqueue(e.Exception);

            client.AddForwardedPort(port);
            port.Start();

            var channel = await Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8080, "10.0.0.1", 4321));
            Assert.IsNotNull(channel);

            using var connection = new NetworkStream(host.Accept(), ownsSocket: true) { ReadTimeout = 5000 };

            await channel.SendDataAsync("bye"u8.ToArray());
            await channel.SendEofAsync();
            await channel.SendCloseAsync();

            var toHost = new byte[3];
            connection.ReadExactly(toHost, 0, toHost.Length);

            Assert.AreEqual("bye", Encoding.ASCII.GetString(toHost));
            Assert.AreEqual(-1, connection.ReadByte());
            Assert.IsTrue(SpinWait.SpinUntil(() => Server.ReceivedMessages.OfType<ChannelCloseMessage>().Any(), TimeSpan.FromSeconds(5)));
            Assert.IsTrue(port.IsStarted);
            Assert.IsEmpty(exceptions);
        }

        [TestMethod]
        [Timeout(10_000)]
        [DataRow("Stop")]
        [DataRow("Dispose")]
        public async Task StopOrDispose_WithAConnectionBeingForwarded_WaitsForTheHostToHangUp(string stopOrDispose)
        {
            StartServer();

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            using var host = new Socket(SocketType.Stream, ProtocolType.Tcp);
            host.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            host.Listen(1);

            using var port = new ForwardedPortRemote("127.0.0.1", 8080, "127.0.0.1", (uint)((IPEndPoint)host.LocalEndPoint!).Port);

            var exceptions = new ConcurrentQueue<Exception>();
            port.Exception += (_, e) => exceptions.Enqueue(e.Exception);

            var closingCount = 0;
            port.Closing += (_, _) => Interlocked.Increment(ref closingCount);

            client.AddForwardedPort(port);
            port.Start();

            var channel = await Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8080, "10.0.0.1", 4321));
            Assert.IsNotNull(channel);

            using var connection = new NetworkStream(host.Accept(), ownsSocket: true) { ReadTimeout = 5000 };

            var stopping = Task.Run(() =>
            {
                if (stopOrDispose == "Stop")
                {
                    port.Stop();
                }
                else
                {
                    port.Dispose();
                }
            });

            Assert.AreEqual(-1, connection.ReadByte());
            Assert.IsFalse(stopping.IsCompleted);

            // The host can still finish what it was sending.
            connection.Write("bye"u8.ToArray(), 0, 3);
            connection.Dispose();

            await stopping;

            var toServer = new byte[3];
            channel.Data.ReadExactly(toServer, 0, toServer.Length);
            Assert.AreEqual("bye", Encoding.ASCII.GetString(toServer));
            Assert.AreEqual(-1, channel.Data.ReadByte());

            Assert.HasCount(1, Server.ReceivedMessages.OfType<ChannelCloseMessage>());
            Assert.IsFalse(port.IsStarted);

            Assert.AreEqual(1, closingCount);
            Assert.HasCount(1, Server.ReceivedMessages.OfType<GlobalRequest>().Where(r => r.RequestName == "cancel-tcpip-forward"));
            Assert.IsEmpty(exceptions);
        }

        [TestMethod]
        [Timeout(10_000)]
        [DataRow("Stop")]
        [DataRow("Dispose")]
        public void StopOrDispose_ServerOpensAChannelBeforeItReplies_RefusesTheChannel(string stopOrDispose)
        {
            StartServer(handleGlobalRequest: async request =>
            {
                if (request.RequestName == "cancel-tcpip-forward")
                {
                    // While our cancel-tcpip-forward is outstanding, we should reject further forwarded-tcpip
                    // channels for this port.
                    Assert.IsNull(await Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8080, "10.0.0.1", 4321)));
                }

                await Server.SendAsync(new RequestSuccessMessage());
            });

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            using var port = new ForwardedPortRemote("127.0.0.1", 8080, "10.0.0.1", 80);

            var exceptions = new ConcurrentQueue<Exception>();
            port.Exception += (_, e) => exceptions.Enqueue(e.Exception);

            var requests = new ConcurrentQueue<PortForwardEventArgs>();
            port.RequestReceived += (_, e) => requests.Enqueue(e);

            client.AddForwardedPort(port);
            port.Start();

            if (stopOrDispose == "Stop")
            {
                port.Stop();
            }
            else
            {
                port.Dispose();
            }

            var failure = Server.ReceivedMessages.OfType<ChannelOpenFailureMessage>().Single();
            Assert.AreEqual(/* SSH_OPEN_ADMINISTRATIVELY_PROHIBITED */ 1u, failure.ReasonCode);
            Assert.IsFalse(port.IsStarted);
            Assert.IsEmpty(requests);
            Assert.IsEmpty(exceptions);
        }

        [TestMethod]
        [Timeout(10_000)]
        public async Task ConnectionLost_WithAConnectionBeingForwarded_ClosesIt()
        {
            StartServer();

            using var client = new SshClient(Server.CreateConnectionInfo());
            client.Connect();

            using var host = new Socket(SocketType.Stream, ProtocolType.Tcp);
            host.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            host.Listen(1);

            var port = new ForwardedPortRemote("127.0.0.1", 8080, "127.0.0.1", (uint)((IPEndPoint)host.LocalEndPoint!).Port);

            var exceptions = new BlockingCollection<Exception>();
            port.Exception += (_, e) => exceptions.Add(e.Exception);

            client.AddForwardedPort(port);
            port.Start();

            var channel = await Server.OpenChannelAsync(new ForwardedTcpipChannelInfo("127.0.0.1", 8080, "10.0.0.1", 4321));
            Assert.IsNotNull(channel);

            using var connection = new NetworkStream(host.Accept(), ownsSocket: true) { ReadTimeout = 5000 };

            Server.Reset();

            Assert.AreEqual(-1, connection.ReadByte());
            Assert.IsTrue(exceptions.TryTake(out var exception, TimeSpan.FromSeconds(5)));
            Assert.IsInstanceOfType<SshConnectionException>(exception);

            // TODO the port does not stop by itself, and stopping it, as disposing the client also does, throws: it tries
            // to send the request to stop listening.
            Assert.IsTrue(port.IsStarted);
            _ = Assert.ThrowsExactly<SshConnectionException>(port.Stop);
        }
    }
}
