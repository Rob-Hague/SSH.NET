#nullable enable
using System;
using System.Threading.Tasks;

using Renci.SshNet.Messages.Connection;
using Renci.SshNet.Tests.TestServer;

namespace Renci.SshNet.Tests.Classes
{
    public abstract class ForwardedPortTestBase : SshServerTestBase
    {
        /// <summary>
        /// Stands in for the host the server forwards to: confirms the channel, sends back whatever the client
        /// sends, and closes the channel after the client's EOF.
        /// </summary>
        protected static readonly Func<ServerChannel, ChannelOpenInfo, Task> Echo = static async (channel, _) =>
        {
            await channel.SendOpenConfirmationAsync();

            var buffer = new byte[1024];
            int read;

            while ((read = await channel.Data.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                await channel.SendDataAsync(buffer.AsSpan().Slice(0, read));
            }

            await channel.SendEofAsync();
            await channel.SendCloseAsync();
        };

        /// <summary>
        /// Starts the ordinary conversation, passing the channels the client opens to <paramref name="handleChannelOpen"/>,
        /// and its requests to start and stop listening for a remote port to <paramref name="handleGlobalRequest"/>. By
        /// default the server agrees to those.
        /// </summary>
        protected void StartServer(
            Func<ServerChannel, ChannelOpenInfo, Task>? handleChannelOpen = null,
            Func<GlobalRequest, Task>? handleGlobalRequest = null)
        {
            // Accept by default rather than reject which SshServer.ServeAsync does.
            handleGlobalRequest ??= request => request.WantReply
                ? Server.SendAsync(request is { RequestName: "tcpip-forward", PortToBind: 0 }
                    ? new RequestSuccessMessage(boundPort: 1111)
                    : new RequestSuccessMessage())
                : Task.CompletedTask;

            Server.Start(async server =>
            {
                await server.ExchangeIdentificationAsync();
                await server.NegotiateAlgorithmsAsync();
                await server.ExchangeKeysAsync();
                await server.AuthenticateAsync();
                await server.ServeAsync(handleChannelOpen: handleChannelOpen, handleGlobalRequest: handleGlobalRequest);
            });
        }
    }
}
