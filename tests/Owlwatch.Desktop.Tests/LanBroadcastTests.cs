using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Xunit;
using Owlwatch.Desktop.Services;

namespace Owlwatch.Desktop.Tests;

public class LanBroadcastTests
{
    private static readonly byte[] Jpeg = [0xff, 0xd8, 0xff, 0xd9];

    [Fact]
    public void AndroidAnnouncementCarriesIdAndPasswordEncodingMatchesAndroid()
    {
        var peer = LanDiscoveryService.TryParseAndroidAnnounce(
            "OWLWATCH_HERE_V1|Owlwatch-ID-13579|41890|Kapalı Ağ", "192.168.1.8", 1);
        Assert.Equal("13579", peer?.BroadcastId);
        Assert.Equal("13579", LanBroadcastIdentity.IdFromServiceName("Owlwatch-ID-13579 (2)"));
        Assert.Equal("w7ZybmVrIMWfaWZyZQ", LanBroadcastIdentity.EncodePassword("örnek şifre"));
        Assert.Equal("örnek şifre", LanBroadcastIdentity.DecodePassword("w7ZybmVrIMWfaWZyZQ"));
        Assert.NotEqual("13579", LanBroadcastIdentity.NewId("13579"));
    }

    [Fact]
    public async Task FirstAuthorizedRequestAsksForCameraAndViewerDisconnectKeepsListenerRunning()
    {
        using var server = new LanStreamServer();
        using var client = new HttpClient();
        int port = GetFreePort();
        server.Start(port, "örnek şifre", "13579");
        var firstViewer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var noViewers = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.ViewersChanged += (count, _) =>
        {
            if (count > 0) firstViewer.TrySetResult();
            else noViewers.TrySetResult();
        };

        using (var wrong = CreateRequest(HttpMethod.Get, port, "/frame", "13579", "bad password"))
        using (var denied = await client.SendAsync(wrong))
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.False(firstViewer.Task.IsCompleted);

        using var frameRequest = CreateRequest(HttpMethod.Get, port, "/frame?wait=1", "13579", "örnek şifre");
        Task<HttpResponseMessage> pendingFrame = client.SendAsync(frameRequest);
        await firstViewer.Task.WaitAsync(TimeSpan.FromSeconds(3));
        server.PublishFrame(Jpeg);
        using var frame = await pendingFrame;
        Assert.Equal(HttpStatusCode.OK, frame.StatusCode);
        Assert.Equal(Jpeg, await frame.Content.ReadAsByteArrayAsync());

        using var disconnect = CreateRequest(HttpMethod.Post, port, "/command", "13579", "örnek şifre");
        disconnect.Content = new StringContent("{\"type\":\"disconnect\"}");
        using var ack = await client.SendAsync(disconnect);
        Assert.Equal(HttpStatusCode.OK, ack.StatusCode);
        await noViewers.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(server.IsRunning);

        server.SetBroadcastId("24680");
        using var oldId = CreateRequest(HttpMethod.Get, port, "/frame", "13579", "örnek şifre");
        using var rejected = await client.SendAsync(oldId);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);

        using var newId = CreateRequest(HttpMethod.Get, port, "/frame", "24680", "örnek şifre");
        using var idle = await client.SendAsync(newId);
        Assert.Equal(HttpStatusCode.NoContent, idle.StatusCode);
    }

    [Fact]
    public async Task ViewerResolvesTheSameBroadcastIdAgainAfterEndpointChanges()
    {
        using var first = new LanStreamServer();
        using var second = new LanStreamServer();
        using var viewer = new LanStreamClient();
        int firstPort = GetFreePort();
        first.Start(firstPort, "örnek şifre", "13579");
        int secondPort = GetFreePort();
        second.Start(secondPort, "örnek şifre", "13579");

        var nextJpeg = new byte[] { 0xff, 0xd8, 0xff, 0xe0, 0xff, 0xd9 };
        string firstFrameUrl = "data:image/jpeg;base64," + Convert.ToBase64String(Jpeg);
        string secondFrameUrl = "data:image/jpeg;base64," + Convert.ToBase64String(nextJpeg);
        var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        first.ViewersChanged += (count, _) => { if (count > 0) first.PublishFrame(Jpeg); };
        second.ViewersChanged += (count, _) => { if (count > 0) second.PublishFrame(nextJpeg); };
        viewer.FrameReceived += frame =>
        {
            if (frame.DataUrl == firstFrameUrl) firstFrame.TrySetResult();
            if (frame.DataUrl == secondFrameUrl) secondFrame.TrySetResult();
        };

        int port = firstPort;
        viewer.ConnectById("13579", "örnek şifre", () => $"127.0.0.1:{Volatile.Read(ref port)}");
        await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(6));
        Volatile.Write(ref port, secondPort);
        first.Stop();
        await secondFrame.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task DirectIpConnectionsStillUseTheNumericPin()
    {
        using var server = new LanStreamServer();
        using var client = new HttpClient();
        int port = GetFreePort();
        server.Start(port, "4816");
        server.PublishFrame(Jpeg);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/frame");
        request.Headers.TryAddWithoutValidation("X-Owl-Pin", "4816");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, int port, string path, string id, string password)
    {
        var request = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}");
        request.Headers.TryAddWithoutValidation(LanBroadcastIdentity.IdHeader, id);
        request.Headers.TryAddWithoutValidation(LanBroadcastIdentity.PasswordHeader, LanBroadcastIdentity.EncodePassword(password));
        return request;
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
