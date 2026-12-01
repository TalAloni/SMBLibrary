using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SMBLibrary.Client;
using SMBLibrary.NetBios;
using SMBLibrary.SMB2;

namespace SMBLibrary.Tests.Client
{
    [TestClass]
    public class NotifyChangeTests
    {
        [TestMethod]
        public void NotifyChange_ImmediateSuccess_DeliversBufferAndContextOnce()
        {
            byte[] changes = FileNotifyInformation.GetBytes(new List<FileNotifyInformation> {
                new FileNotifyInformation { Action = FileAction.Added, FileName = "new.txt" }
            });
            WithNotifyResponse(new ChangeNotifyResponse { OutputBuffer = changes }, store =>
            {
                object context = new object();
                int callbacks = 0;
                NTStatus result = store.NotifyChange(out object request, new FileID(), NotifyChangeFilter.FileName,
                    false, 4096, (status, buffer, state) =>
                    {
                        callbacks++;
                        Assert.AreEqual(NTStatus.STATUS_SUCCESS, status);
                        CollectionAssert.AreEqual(changes, buffer);
                        Assert.AreSame(context, state);
                    }, context);

                Assert.AreEqual(NTStatus.STATUS_SUCCESS, result);
                Assert.IsNull(request);
                Assert.AreEqual(1, callbacks);
            });
        }

        [TestMethod]
        public void NotifyChange_Pending_ReturnsAsyncIdWithoutInvokingCallback()
        {
            ErrorResponse pending = new ErrorResponse(SMB2CommandName.ChangeNotify, NTStatus.STATUS_PENDING);
            pending.Header.IsAsync = true;
            pending.Header.AsyncID = 42;
            WithNotifyResponse(pending, store =>
            {
                int callbacks = 0;
                NTStatus result = store.NotifyChange(out object request, new FileID(), NotifyChangeFilter.FileName,
                    false, 4096, (status, buffer, state) => callbacks++, null);

                Assert.AreEqual(NTStatus.STATUS_PENDING, result);
                Assert.AreEqual(42UL, request);
                Assert.AreEqual(0, callbacks);
            });
        }

        private static void WithNotifyResponse(SMB2Command response, Action<SMB2FileStore> test)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            SMB2Client client = new SMB2Client();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                Task<bool> connect = Task.Run(() => client.Connect(IPAddress.Loopback, SMBTransportType.DirectTCPTransport, port));
                using (TcpClient peer = listener.AcceptTcpClient())
                {
                    peer.ReceiveTimeout = SMB2Client.DefaultResponseTimeoutInMilliseconds;
                    NetworkStream stream = peer.GetStream();
                    Reply(stream, new NegotiateResponse { DialectRevision = SMB2Dialect.SMB202,
                        SystemTime = DateTime.UtcNow, ServerStartTime = DateTime.UtcNow });
                    Assert.IsTrue(connect.GetAwaiter().GetResult());
                    Task reply = Task.Run(() => Reply(stream, response));
                    try
                    {
                        test(new SMB2FileStore(client, 1, false));
                    }
                    finally
                    {
                        reply.GetAwaiter().GetResult();
                        client.Disconnect();
                    }
                }
            }
            finally
            {
                listener.Stop();
            }
        }

        private static void Reply(NetworkStream stream, SMB2Command response)
        {
            BinaryReader reader = new BinaryReader(stream);
            byte[] header = reader.ReadBytes(SessionPacket.HeaderLength);
            Assert.AreEqual(SessionPacket.HeaderLength, header.Length);
            int length = SessionPacket.GetSessionPacketLength(header, 0) - header.Length;
            byte[] payload = reader.ReadBytes(length);
            Assert.AreEqual(length, payload.Length);
            SMB2Command request = SMB2Command.ReadRequest(payload, 0);
            Assert.AreEqual(response.CommandName, request.CommandName);
            response.Header.MessageID = request.MessageID;
            response.Header.Credits = 1;
            byte[] packet = new SessionMessagePacket { Trailer = response.GetBytes() }.GetBytes();
            stream.Write(packet, 0, packet.Length);
        }
    }
}
