#nullable enable
using System;

using Renci.SshNet.Common;

namespace Renci.SshNet.Tests.TestServer
{
    /// <summary>
    /// An <c>SSH_MSG_GLOBAL_REQUEST</c> as the test server reads it.
    /// </summary>
    /// <remarks>
    /// The library's own port forwarding request messages can be sent but not read.
    /// </remarks>
    public sealed class GlobalRequest : SshData
    {
        public string RequestName { get; private set; } = string.Empty;

        public bool WantReply { get; private set; }

        /// <summary>
        /// Gets the address to listen on, when <see cref="RequestName"/> is <c>tcpip-forward</c> or
        /// <c>cancel-tcpip-forward</c>; otherwise, <see langword="null"/>.
        /// </summary>
        public string? AddressToBind { get; private set; }

        /// <summary>Gets the port to listen on, for the same requests as <see cref="AddressToBind"/>.</summary>
        public uint? PortToBind { get; private set; }

        protected override void LoadData()
        {
            RequestName = ReadString();
            WantReply = ReadBoolean();

            if (RequestName is "tcpip-forward" or "cancel-tcpip-forward")
            {
                AddressToBind = ReadString();
                PortToBind = ReadUInt32();
            }
        }

        protected override void SaveData()
        {
            throw new NotSupportedException();
        }
    }
}
