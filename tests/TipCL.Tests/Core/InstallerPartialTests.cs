// P1「半成品版本」:安装器以前先把 <version>.json 落盘,再下 jar/库/资源。
// 中途取消或断网就留下一个「json 在、客户端 jar 没有」的目录,而 HasVersion 只认 json ——
// 于是版本被当成已安装,装 loader 时跳过补装,启动时才报「客户端 jar 缺失」,用户只能反复点重装。
//
// 修法两条,这里各钉一条:
//   1) Installer._install_json 把 json 写到最后一步:任何一步失败都不会新增半成品;
//   2) Instance.HasVersion 要求「json + 能找到客户端 jar(自己的或 inheritsFrom 父版本的)」,
//      老版本留下的半成品因此会被识别出来 —— 修复入口(Repair)仍能读到 json、照常补全。
//
// 全走本机假源,不触网。
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class InstallerPartialTests : IDisposable
{
    private const string VersionId = "1.99.0-partial-test";
    private const string ChildId = "fabric-loader-0.99-1.99.0-partial-test";

    private readonly Instance _inst = Instances.CreateUniqueInstance("半成品", "半成品");

    public void Dispose()
    {
        try
        {
            _inst.Delete();
        }
        catch (Exception)
        {
        }
    }

    [Fact]
    public void FailedInstall_LeavesNoVersionJson()
    {
        using StaticHttpServer server = new StaticHttpServer(Array.Empty<byte>(), status: 404);
        PyDict vjson = VersionJson(VersionId, server.Url, size: 4096, sha1: new string('0', 40));

        Installer installer = new Installer(_inst);
        Assert.ThrowsAny<Exception>(() => installer._install_json(VersionId, vjson));

        // 关键断言:失败的安装不能留下「已安装」的标记
        Assert.False(File.Exists(Path.Combine(_inst.VersionsDir(), VersionId, VersionId + ".json")),
            "安装失败后仍写了版本 json —— HasVersion 会把它当成已安装,启动时才报 jar 缺失");
        Assert.False(_inst.HasVersion(VersionId));
    }

    [Fact]
    public void SuccessfulInstall_WritesJsonAfterJar()
    {
        byte[] jar = Encoding.ASCII.GetBytes("PK\u0003\u0004 fake jar body for install test");
        using StaticHttpServer server = new StaticHttpServer(jar);
        PyDict vjson = VersionJson(VersionId, server.Url, jar.Length, Sha1(jar));

        new Installer(_inst)._install_json(VersionId, vjson);

        string dir = Path.Combine(_inst.VersionsDir(), VersionId);
        Assert.True(File.Exists(Path.Combine(dir, VersionId + ".jar")), "客户端 jar 没下下来");
        Assert.True(File.Exists(Path.Combine(dir, VersionId + ".json")), "安装成功后必须写版本 json");
        Assert.True(_inst.HasVersion(VersionId));
        Assert.True(_inst.IsVersionComplete(VersionId));
    }

    [Fact]
    public void IsVersionComplete_RejectsJsonOnly_AndFollowsInheritsFromJar()
    {
        string dir = Path.Combine(_inst.VersionsDir(), VersionId);
        Directory.CreateDirectory(dir);
        Utils.WriteJson(Path.Combine(dir, VersionId + ".json"), VersionJson(VersionId, "http://127.0.0.1:1/x.jar", 1, new string('0', 40)));

        // 只有 json(老安装器留下的半成品):版本定义在,但没装完
        Assert.True(_inst.HasVersion(VersionId), "json 在 = 版本定义在(安装器现在最后才写它)");
        Assert.False(_inst.IsVersionComplete(VersionId), "json-only 不能算装完 —— 启动会报 jar 缺失");

        // jar 到位 → 完整
        File.WriteAllBytes(Path.Combine(dir, VersionId + ".jar"), new byte[] { 0x50, 0x4b, 3, 4 });
        Assert.True(_inst.HasVersion(VersionId));
        Assert.True(_inst.IsVersionComplete(VersionId));

        // 继承版本:自己没有 jar,但 inheritsFrom 的父版本 jar 在 → 算装好
        string childDir = Path.Combine(_inst.VersionsDir(), ChildId);
        Directory.CreateDirectory(childDir);
        Utils.WriteJson(Path.Combine(childDir, ChildId + ".json"), PyDict.Of(
            "id", ChildId,
            "inheritsFrom", VersionId,
            "libraries", new System.Collections.Generic.List<object>()));
        Assert.True(_inst.IsVersionComplete(ChildId));

        // 父版本 jar 没了:子版本也不再算完整(启动同样会报 jar 缺失)
        File.Delete(Path.Combine(dir, VersionId + ".jar"));
        Assert.False(_inst.IsVersionComplete(VersionId));
        Assert.False(_inst.IsVersionComplete(ChildId));
    }

    [Fact]
    public void Repair_CompletesALegacyHalfInstall()
    {
        // 老版本安装器留下的半成品:json 在、jar 不在。修复入口必须能把它补全,
        // 而不是只报「客户端 jar 缺失」把用户困在死循环里。
        byte[] jar = Encoding.ASCII.GetBytes("PK\u0003\u0004 legacy half install jar");
        using StaticHttpServer server = new StaticHttpServer(jar);
        string dir = Path.Combine(_inst.VersionsDir(), VersionId);
        Directory.CreateDirectory(dir);
        Utils.WriteJson(Path.Combine(dir, VersionId + ".json"), VersionJson(VersionId, server.Url, jar.Length, Sha1(jar)));
        Assert.False(_inst.IsVersionComplete(VersionId), "半成品不该算装完(用例前提)");

        string message = Repair.RepairVersion(new Installer(_inst), VersionId);

        Assert.Contains(VersionId, message, StringComparison.Ordinal);
        Assert.Equal(jar, File.ReadAllBytes(Path.Combine(dir, VersionId + ".jar")));
        Assert.True(_inst.IsVersionComplete(VersionId), "修复后必须算装完");
    }

    private static PyDict VersionJson(string id, string url, long size, string sha1) => PyDict.Of(
        "id", id,
        "downloads", PyDict.Of("client", PyDict.Of("url", url, "size", size, "sha1", sha1)),
        "libraries", new System.Collections.Generic.List<object>());

    private static string Sha1(byte[] bytes) => Convert.ToHexString(SHA1.HashData(bytes)).ToLowerInvariant();

    /// <summary>
    /// 固定应答的假下载源:任何 GET 都回同一份 body(200)或同一个错误码。
    /// 对 Range 探测也回 200 —— DownloadManager 会据此退回单连接,正好只要一条下载路径。
    /// </summary>
    private sealed class StaticHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly byte[] _payload;
        private readonly int _status;
        private readonly Thread _accept;

        public string Url { get; }

        public StaticHttpServer(byte[] payload, int status = 200)
        {
            _payload = payload;
            _status = status;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/file.bin";
            _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "fake-http-static" };
            _accept.Start();
        }

        private void AcceptLoop()
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    return;
                }
                Thread worker = new Thread(() => Serve(client)) { IsBackground = true, Name = "fake-http-conn" };
                worker.Start();
            }
        }

        private void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    DownloadCancelTests.ReadHeaders(stream);
                    string reason = _status == 200 ? "OK" : "Error";
                    byte[] head = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 " + _status + " " + reason + "\r\nContent-Type: application/octet-stream\r\n" +
                        "Content-Length: " + _payload.Length + "\r\nConnection: close\r\n\r\n");
                    stream.Write(head, 0, head.Length);
                    if (_status == 200 && _payload.Length > 0)
                    {
                        stream.Write(_payload, 0, _payload.Length);
                    }
                    stream.Flush();
                }
                catch (Exception)
                {
                }
            }
        }

        public void Dispose()
        {
            try
            {
                _listener.Stop();
            }
            catch (Exception)
            {
            }
        }
    }
}
