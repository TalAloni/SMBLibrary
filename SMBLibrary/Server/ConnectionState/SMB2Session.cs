/* Copyright (C) 2014-2020 Tal Aloni <tal.aloni.il@gmail.com>. All rights reserved.
 * 
 * You can redistribute this program and/or modify it under the terms of
 * the GNU Lesser Public License as published by the Free Software Foundation,
 * either version 3 of the License, or (at your option) any later version.
 */
using System;
using System.Collections.Generic;
using System.IO;
using SMBLibrary.SMB2;
using Utilities;

namespace SMBLibrary.Server
{
    internal class SMB2Session
    {
        private SMB2ConnectionState m_connection;
        private ulong m_sessionID;
        private byte[] m_sessionKey;
        private SecurityContext m_securityContext;
        private DateTime m_creationDT;
        private bool m_signingRequired;
        private byte[] m_signingKey;

        // Key is TreeID
        private Dictionary<uint, ISMBShare> m_connectedTrees = new Dictionary<uint, ISMBShare>();
        private uint m_nextTreeID = 1; // TreeID uniquely identifies a tree connect within the scope of the session

        // Key is the volatile portion of the FileID
        private Dictionary<ulong, OpenFileObject> m_openFiles = new Dictionary<ulong, OpenFileObject>();
        private ulong m_nextVolatileFileID = 1;

        // Key is the volatile portion of the FileID
        private Dictionary<ulong, OpenSearch> m_openSearches = new Dictionary<ulong, OpenSearch>();

        // Key is TreeID
        private Dictionary<uint, TreeRequestQueue> m_treeRequestQueues = new Dictionary<uint, TreeRequestQueue>();

        public SMB2Session(SMB2ConnectionState connection, ulong sessionID, string userName, string machineName, byte[] sessionKey, object accessToken, bool signingRequired, byte[] signingKey)
        {
            m_connection = connection;
            m_sessionID = sessionID;
            m_sessionKey = sessionKey;
            m_securityContext = new SecurityContext(userName, machineName, connection.ClientEndPoint, connection.AuthenticationContext, accessToken);
            m_creationDT = DateTime.UtcNow;
            m_signingRequired = signingRequired;
            m_signingKey = signingKey;
        }

        private uint? AllocateTreeID()
        {
            for (uint offset = 0; offset < UInt32.MaxValue; offset++)
            {
                uint treeID = (uint)(m_nextTreeID + offset);
                if (treeID == 0 || treeID == 0xFFFFFFFF)
                {
                    continue;
                }
                if (!m_connectedTrees.ContainsKey(treeID))
                {
                    m_nextTreeID = (uint)(treeID + 1);
                    return treeID;
                }
            }
            return null;
        }

        public uint? AddConnectedTree(ISMBShare share)
        {
            lock (m_connectedTrees)
            {
                uint? treeID = AllocateTreeID();
                if (treeID.HasValue)
                {
                    m_connectedTrees.Add(treeID.Value, share);
                }
                return treeID;
            }
        }

        public ISMBShare GetConnectedTree(uint treeID)
        {
            ISMBShare result;
            m_connectedTrees.TryGetValue(treeID, out result);
            return result;
        }

        public void DisconnectTree(uint treeID)
        {
            ISMBShare share;
            m_connectedTrees.TryGetValue(treeID, out share);
            if (share != null)
            {
                lock (m_openFiles)
                {
                    List<ulong> fileIDList = new List<ulong>(m_openFiles.Keys);
                    foreach (ulong fileID in fileIDList)
                    {
                        OpenFileObject openFile = m_openFiles[fileID];
                        if (openFile.TreeID == treeID)
                        {
                            share.FileStore.CloseFile(openFile.Handle);
                            m_openFiles.Remove(fileID);
                        }
                    }
                }
                lock (m_connectedTrees)
                {
                    m_connectedTrees.Remove(treeID);
                }
            }
        }

        public bool IsTreeConnected(uint treeID)
        {
            return m_connectedTrees.ContainsKey(treeID);
        }

        // VolatileFileID MUST be unique for all volatile handles within the scope of a session
        private ulong? AllocateVolatileFileID()
        {
            for (ulong offset = 0; offset < UInt64.MaxValue; offset++)
            {
                ulong volatileFileID = (ulong)(m_nextVolatileFileID + offset);
                if (volatileFileID == 0 || volatileFileID == 0xFFFFFFFFFFFFFFFF)
                {
                    continue;
                }
                if (!m_openFiles.ContainsKey(volatileFileID))
                {
                    m_nextVolatileFileID = (ulong)(volatileFileID + 1);
                    return volatileFileID;
                }
            }
            return null;
        }

        public FileID? AddOpenFile(uint treeID, string shareName, string relativePath, object handle, FileAccess fileAccess)
        {
            lock (m_openFiles)
            {
                ulong? volatileFileID = AllocateVolatileFileID();
                if (volatileFileID.HasValue)
                {
                    FileID fileID = new FileID();
                    fileID.Volatile = volatileFileID.Value;
                    // [MS-SMB2] FileId.Persistent MUST be set to Open.DurableFileId.
                    // Note: We don't support durable handles so we use volatileFileID.
                    fileID.Persistent = volatileFileID.Value;
                    m_openFiles.Add(volatileFileID.Value, new OpenFileObject(treeID, shareName, relativePath, handle, fileAccess));
                    return fileID;
                }
            }
            return null;
        }

        public OpenFileObject GetOpenFileObject(FileID fileID)
        {
            OpenFileObject result;
            m_openFiles.TryGetValue(fileID.Volatile, out result);
            return result;
        }

        public void RemoveOpenFile(FileID fileID)
        {
            lock (m_openFiles)
            {
                m_openFiles.Remove(fileID.Volatile);
            }
            lock (m_openSearches)
            {
                m_openSearches.Remove(fileID.Volatile);
            }
        }

        public List<OpenFileInformation> GetOpenFilesInformation()
        {
            List<OpenFileInformation> result = new List<OpenFileInformation>();
            lock (m_openFiles)
            {
                foreach (OpenFileObject openFile in m_openFiles.Values)
                {
                    result.Add(new OpenFileInformation(openFile.ShareName, openFile.Path, openFile.FileAccess, openFile.OpenedDT));
                }
            }
            return result;
        }

        public OpenSearch AddOpenSearch(FileID fileID, List<QueryDirectoryFileInformation> entries, int enumerationLocation)
        {
            OpenSearch openSearch = new OpenSearch(entries, enumerationLocation);
            lock (m_openSearches)
            {
                m_openSearches.Add(fileID.Volatile, openSearch);
            }
            return openSearch;
        }

        public OpenSearch GetOpenSearch(FileID fileID)
        {
            OpenSearch openSearch;
            lock (m_openSearches)
            {
                m_openSearches.TryGetValue(fileID.Volatile, out openSearch);
            }
            return openSearch;
        }

        public void RemoveOpenSearch(FileID fileID)
        {
            lock (m_openSearches)
            {
                m_openSearches.Remove(fileID.Volatile);
            }
        }

        /// <summary>
        /// Adds a request chain to the tree's queue.
        /// Returns true if the caller should start processing the queue (i.e. no thread is currently processing it).
        /// </summary>
        public bool EnqueueTreeRequest(uint treeID, List<SMB2Command> requestChain)
        {
            lock (m_treeRequestQueues)
            {
                TreeRequestQueue queue;
                if (!m_treeRequestQueues.TryGetValue(treeID, out queue))
                {
                    queue = new TreeRequestQueue();
                    m_treeRequestQueues.Add(treeID, queue);
                }
                queue.Requests.Enqueue(requestChain);
                if (queue.IsProcessing)
                {
                    return false;
                }
                queue.IsProcessing = true;
                return true;
            }
        }

        /// <summary>
        /// Returns the next request chain of the tree, or null (and stops processing) if there are no more.
        /// </summary>
        public List<SMB2Command> DequeueTreeRequest(uint treeID)
        {
            lock (m_treeRequestQueues)
            {
                TreeRequestQueue queue;
                if (!m_treeRequestQueues.TryGetValue(treeID, out queue))
                {
                    return null;
                }
                if (queue.Requests.Count == 0)
                {
                    m_treeRequestQueues.Remove(treeID);
                    return null;
                }
                return queue.Requests.Dequeue();
            }
        }

        /// <summary>
        /// Free all resources used by this session
        /// </summary>
        public void Close()
        {
            List<uint> treeIDList;
            lock (m_connectedTrees)
            {
                treeIDList = new List<uint>(m_connectedTrees.Keys);
            }
            foreach (uint treeID in treeIDList)
            {
                DisconnectTree(treeID);
            }
        }

        public byte[] SessionKey
        {
            get
            {
                return m_sessionKey;
            }
        }

        public SecurityContext SecurityContext
        {
            get
            {
                return m_securityContext;
            }
        }

        public string UserName
        {
            get
            {
                return m_securityContext.UserName;
            }
        }

        public string MachineName
        {
            get
            {
                return m_securityContext.MachineName;
            }
        }

        public DateTime CreationDT
        {
            get
            {
                return m_creationDT;
            }
        }

        public bool SigningRequired
        {
            get
            {
                return m_signingRequired;
            }
        }

        public byte[] SigningKey
        {
            get
            {
                return m_signingKey;
            }
        }
    }
}
