/* Copyright (C) 2026 Tal Aloni <tal.aloni.il@gmail.com>. All rights reserved.
 * 
 * You can redistribute this program and/or modify it under the terms of
 * the GNU Lesser Public License as published by the Free Software Foundation,
 * either version 3 of the License, or (at your option) any later version.
 */
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SMBLibrary.Authentication.GSSAPI;
using SMBLibrary.Authentication.NTLM;
using SMBLibrary.Client;
using SMBLibrary.Server;
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;

namespace SMBLibrary.Tests.IntegrationTests
{
    [TestClass]
    public class ParallelTreeRequestsTests
    {
        private static Random s_seedGenerator = new Random();

        private int m_serverPort;
        private SMBServer m_server;
        private BlockingFileStore m_slowStore;

        [TestInitialize]
        public void Initialize()
        {
            m_serverPort = 1000 + new Random(s_seedGenerator.Next()).Next(50000);
            m_slowStore = new BlockingFileStore();
            SMBShareCollection shares = new SMBShareCollection();
            shares.Add(new FileSystemShare("Slow", m_slowStore));
            BlockingFileStore fastStore = new BlockingFileStore();
            fastStore.Release.Set();
            shares.Add(new FileSystemShare("Fast", fastStore));
            IGSSMechanism gssMechanism = new IndependentNTLMAuthenticationProvider((username) => "password");
            GSSProvider gssProvider = new GSSProvider(gssMechanism);
            m_server = new SMBServer(shares, gssProvider);
            m_server.Start(IPAddress.Loopback, SMBTransportType.DirectTCPTransport, m_serverPort, false, true, false, null);
        }

        [TestCleanup]
        public void Cleanup()
        {
            m_slowStore.Release.Set();
            m_server.Stop();
        }

        [TestMethod]
        public void When_RequestToOneShareIsBlocked_RequestsToOtherSharesOnTheSameConnectionAreProcessed()
        {
            // Arrange
            SMB2Client client = new SMB2Client();
            client.Connect(IPAddress.Loopback, SMBTransportType.DirectTCPTransport, m_serverPort);
            Assert.AreEqual(NTStatus.STATUS_SUCCESS, client.Login("", "John", "password"));
            NTStatus status;
            ISMBFileStore slowShare = client.TreeConnect("Slow", out status);
            Assert.AreEqual(NTStatus.STATUS_SUCCESS, status);
            ISMBFileStore fastShare = client.TreeConnect("Fast", out status);
            Assert.AreEqual(NTStatus.STATUS_SUCCESS, status);

            NTStatus slowStatus = NTStatus.STATUS_PENDING;
            Thread slowThread = new Thread(delegate()
            {
                slowStatus = OpenAndClose(slowShare, "File.txt");
            });
            slowThread.Start();
            Assert.IsTrue(m_slowStore.Entered.WaitOne(5000));

            // Act
            NTStatus fastStatus = NTStatus.STATUS_PENDING;
            Thread fastThread = new Thread(delegate()
            {
                fastStatus = OpenAndClose(fastShare, "File.txt");
            });
            fastThread.Start();
            bool fastCompleted = fastThread.Join(5000);

            // Assert
            Assert.IsTrue(fastCompleted);
            Assert.AreEqual(NTStatus.STATUS_SUCCESS, fastStatus);
            Assert.IsTrue(slowThread.IsAlive);

            m_slowStore.Release.Set();
            Assert.IsTrue(slowThread.Join(5000));
            Assert.AreEqual(NTStatus.STATUS_SUCCESS, slowStatus);
            client.Disconnect();
        }

        private static NTStatus OpenAndClose(ISMBFileStore share, string path)
        {
            object handle;
            FileStatus fileStatus;
            NTStatus status = share.CreateFile(out handle, out fileStatus, path, AccessMask.GENERIC_READ, FileAttributes.Normal, ShareAccess.Read, CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE, null);
            if (status == NTStatus.STATUS_SUCCESS)
            {
                share.CloseFile(handle);
            }
            return status;
        }

        /// <summary>
        /// A file store whose CreateFile waits until Release is signaled.
        /// </summary>
        private class BlockingFileStore : INTFileStore
        {
            public ManualResetEvent Entered = new ManualResetEvent(false);
            public ManualResetEvent Release = new ManualResetEvent(false);

            public NTStatus CreateFile(out object handle, out FileStatus fileStatus, string path, AccessMask desiredAccess, FileAttributes fileAttributes, ShareAccess shareAccess, CreateDisposition createDisposition, CreateOptions createOptions, SecurityContext securityContext)
            {
                Entered.Set();
                Release.WaitOne(30000);
                handle = new object();
                fileStatus = FileStatus.FILE_OPENED;
                return NTStatus.STATUS_SUCCESS;
            }

            public NTStatus CloseFile(object handle) { return NTStatus.STATUS_SUCCESS; }

            public NTStatus ReadFile(out byte[] data, object handle, long offset, int maxCount) { data = null; return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus WriteFile(out int numberOfBytesWritten, object handle, long offset, byte[] data) { numberOfBytesWritten = 0; return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus FlushFileBuffers(object handle) { return NTStatus.STATUS_SUCCESS; }

            public NTStatus LockFile(object handle, long byteOffset, long length, bool exclusiveLock) { return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus UnlockFile(object handle, long byteOffset, long length) { return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus QueryDirectory(out List<QueryDirectoryFileInformation> result, object handle, string fileName, FileInformationClass informationClass) { result = null; return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus GetFileInformation(out FileInformation result, object handle, FileInformationClass informationClass)
            {
                if (informationClass == FileInformationClass.FileNetworkOpenInformation)
                {
                    result = new FileNetworkOpenInformation();
                    return NTStatus.STATUS_SUCCESS;
                }
                result = null;
                return NTStatus.STATUS_NOT_SUPPORTED;
            }

            public NTStatus SetFileInformation(object handle, FileInformation information) { return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus GetFileSystemInformation(out FileSystemInformation result, FileSystemInformationClass informationClass) { result = null; return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus SetFileSystemInformation(FileSystemInformation information) { return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus GetSecurityInformation(out SecurityDescriptor result, object handle, SecurityInformation securityInformation) { result = null; return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus SetSecurityInformation(object handle, SecurityInformation securityInformation, SecurityDescriptor securityDescriptor) { return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus NotifyChange(out object ioRequest, object handle, NotifyChangeFilter completionFilter, bool watchTree, int outputBufferSize, OnNotifyChangeCompleted onNotifyChangeCompleted, object context) { ioRequest = null; return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus Cancel(object ioRequest) { return NTStatus.STATUS_NOT_SUPPORTED; }

            public NTStatus DeviceIOControl(object handle, uint ctlCode, byte[] input, out byte[] output, int maxOutputLength) { output = null; return NTStatus.STATUS_NOT_SUPPORTED; }
        }
    }
}
