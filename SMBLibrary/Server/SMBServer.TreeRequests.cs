/* Copyright (C) 2026 Tal Aloni <tal.aloni.il@gmail.com>. All rights reserved.
 * 
 * You can redistribute this program and/or modify it under the terms of
 * the GNU Lesser Public License as published by the Free Software Foundation,
 * either version 3 of the License, or (at your option) any later version.
 */
using System;
using System.Collections.Generic;
using System.Threading;
using SMBLibrary.NetBios;
using SMBLibrary.SMB2;
using Utilities;

namespace SMBLibrary.Server
{
    public partial class SMBServer
    {
        /// <summary>
        /// A client typically uses a single connection for all of the shares it has open on a server.
        /// To prevent a slow operation on one share from blocking requests to other shares, the SMB2 requests of each tree connect
        /// are processed on a separate thread, in the order they were received. Requests that are not tied to a tree connect
        /// (NEGOTIATE, SESSION_SETUP, LOGOFF, TREE_CONNECT, ECHO, CANCEL) are processed in order on the receive thread.
        /// </summary>
        /// <returns>true if the packet was queued, false if it should be processed by the caller</returns>
        private bool TryQueueTreeRequest(SessionPacket packet, ConnectionState state)
        {
            SMB2ConnectionState smb2State = state as SMB2ConnectionState;
            if (smb2State == null || !(packet is SessionMessagePacket) || !SMB2Header.IsValidSMB2Header(packet.Trailer))
            {
                return false;
            }

            List<SMB2Command> requestChain;
            try
            {
                requestChain = SMB2Command.ReadRequestChain(packet.Trailer, 0);
            }
            catch
            {
                // ProcessPacket will log the error and close the connection
                return false;
            }

            SMB2Command request = requestChain[0];
            if (request is NegotiateRequest || request is SessionSetupRequest || request is LogoffRequest || request is TreeConnectRequest ||
                request is EchoRequest || request is CancelRequest || request.Header.IsAsync || request.Header.TreeID == 0)
            {
                return false;
            }

            SMB2Session session = smb2State.GetSession(request.Header.SessionID);
            if (session == null)
            {
                return false;
            }

            uint treeID = request.Header.TreeID;
            if (session.EnqueueTreeRequest(treeID, requestChain))
            {
                Thread thread = new Thread(delegate()
                {
                    ProcessTreeRequests(smb2State, session, treeID);
                });
                thread.IsBackground = true;
                thread.Start();
            }
            return true;
        }

        private void ProcessTreeRequests(SMB2ConnectionState smb2State, SMB2Session session, uint treeID)
        {
            List<SMB2Command> requestChain;
            while ((requestChain = session.DequeueTreeRequest(treeID)) != null)
            {
                ConnectionState state = smb2State;
                state.LogToServer(Severity.Verbose, "SMB2 request chain received: {0} requests, First request: {1}", requestChain.Count, requestChain[0].CommandName.ToString());
                try
                {
                    ProcessSMB2RequestChain(requestChain, ref state);
                }
                catch (Exception ex)
                {
                    state.LogToServer(Severity.Error, "Unhandled exception while processing {0}: {1}", requestChain[0].CommandName.ToString(), ex.ToString());
                    state.ClientSocket.Close();
                }
            }
        }
    }
}
