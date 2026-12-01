using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SMBLibrary.Client;

namespace SMBLibrary.Tests.Client
{
    [TestClass]
    public class SambaNotifyChangeTests
    {
        // LOCAL_ROOT is the writable filesystem path corresponding to the root of SHARE.
        // Set it to opt in. HOST is an IP address; PORT defaults to 445.
        [TestMethod]
        [TestCategory("SambaIntegration")]
        public void NotifyChange_ReportsAllFilesCreatedBetweenWatches()
        {
            string root = Environment.GetEnvironmentVariable("SMB_TEST_LOCAL_ROOT");
            if (String.IsNullOrEmpty(root))
            {
                Assert.Inconclusive("Set SMB_TEST_LOCAL_ROOT to run the Samba integration test.");
            }
            IPAddress address = IPAddress.Parse(Required("HOST"));
            int port = Int32.Parse(Environment.GetEnvironmentVariable("SMB_TEST_PORT") ?? "445");
            string share = Required("SHARE");
            string user = Required("USER");
            string password = Required("PASSWORD");
            string domain = Environment.GetEnvironmentVariable("SMB_TEST_DOMAIN") ?? String.Empty;
            string directory = "notify-" + Guid.NewGuid().ToString("N");
            string path = Path.Combine(root, directory);
            string[] names = Enumerable.Range(0, 100).Select(i => "file-" + i).ToArray();
            Assert.IsTrue(Directory.Exists(root), "The configured local root must already exist.");
            Directory.CreateDirectory(path);
            SMB2Client client = new SMB2Client(5000, true, false);
            try
            {
                Assert.IsTrue(client.Connect(address, SMBTransportType.DirectTCPTransport, port));
                Assert.AreEqual(NTStatus.STATUS_SUCCESS, client.Login(domain, user, password, AuthenticationMethod.NTLMv2));
                ISMBFileStore store = client.TreeConnect(share, out NTStatus status);
                Assert.AreEqual(NTStatus.STATUS_SUCCESS, status);
                Assert.AreEqual(NTStatus.STATUS_SUCCESS, store.CreateFile(out object handle, out _, directory,
                    AccessMask.GENERIC_READ, SMBLibrary.FileAttributes.Directory, ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete,
                    CreateDisposition.FILE_OPEN, CreateOptions.FILE_DIRECTORY_FILE, null));
                try
                {
                    HashSet<string> observed = new HashSet<string>();
                    Stopwatch elapsed = Stopwatch.StartNew();
                    bool firstWatch = true;
                    while (observed.Count < names.Length)
                    {
                        TimeSpan remaining = TimeSpan.FromSeconds(30) - elapsed.Elapsed;
                        Assert.IsTrue(remaining > TimeSpan.Zero, "Timed out after receiving {0} filenames.", observed.Count);
                        var completion = new TaskCompletionSource<byte[]>();
                        status = store.NotifyChange(out _, handle, NotifyChangeFilter.FileName, false, 65536,
                            (result, buffer, context) =>
                            {
                                if (result == NTStatus.STATUS_SUCCESS)
                                    completion.TrySetResult(buffer);
                                else
                                    completion.TrySetException(new IOException("Notification completed with " + result));
                            }, null);
                        Assert.IsTrue(status == NTStatus.STATUS_PENDING || status == NTStatus.STATUS_SUCCESS,
                            "NotifyChange returned {0} after receiving {1} filenames.", status, observed.Count);
                        if (firstWatch)
                        {
                            firstWatch = false;
                            foreach (string name in names)
                            {
                                File.WriteAllBytes(Path.Combine(path, name), new byte[0]);
                            }
                        }
                        Assert.IsTrue(completion.Task.Wait(remaining), "No completion after receiving {0} filenames.", observed.Count);
                        foreach (FileNotifyInformation item in FileNotifyInformation.ReadList(completion.Task.Result, 0))
                        {
                            if (item.Action == FileAction.Added)
                                observed.Add(item.FileName);
                        }
                    }
                    CollectionAssert.AreEquivalent(names, observed.ToArray());
                }
                finally
                {
                    store.CloseFile(handle);
                }
            }
            finally
            {
                client.Disconnect();
                foreach (string name in names)
                    File.Delete(Path.Combine(path, name));
                // A mapped drive may briefly retain an open handle after the files are closed.
                Stopwatch cleanup = Stopwatch.StartNew();
                while (true)
                {
                    try
                    {
                        Directory.Delete(path);
                        break;
                    }
                    catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020) && cleanup.ElapsedMilliseconds < 5000)
                    {
                        System.Threading.Thread.Sleep(50);
                    }
                }
            }
        }

        private static string Required(string key)
        {
            string value = Environment.GetEnvironmentVariable("SMB_TEST_" + key);
            Assert.IsFalse(String.IsNullOrEmpty(value), "Set SMB_TEST_{0} to run the Samba integration test.", key);
            return value;
        }
    }
}
