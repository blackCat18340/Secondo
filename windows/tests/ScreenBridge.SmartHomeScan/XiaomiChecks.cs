using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenBridge.Host.SmartHome;

internal static class XiaomiChecks
{
    private static readonly XiaomiAccount Account = new()
    {
        UserId = "123", Security = Convert.ToBase64String(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray()),
        ServiceToken = "fixture-token", Agent = "Fixture/1.0", Region = "tw",
    };

    internal static async Task RunAsync()
    {
        // RFC 6229, 40-bit key, offset 1024.
        Require(Convert.ToHexString(XiaomiCloudClient.Rc4Drop([1, 2, 3, 4, 5], new byte[16]))
            == "30ABBCC7C20B01609F23EE2D5F6BB7DF", "RC4-drop1024 vector");
        string nonce = XiaomiCloudClient.CreateNonce(DateTimeOffset.UnixEpoch.AddMinutes(1), [0,1,2,3,4,5,6,7]);
        Require(nonce == "AAECAwQFBgcAAAAB", "nonce byte order");
        byte[] key = Convert.FromBase64String(XiaomiCloudClient.SignedNonce(Account.Security, nonce));
        var fields = XiaomiCloudClient.EncryptedFields("/miotspec/prop/get", "{\"params\":[]}", Account.Security, nonce);
        Require(Encoding.UTF8.GetString(XiaomiCloudClient.Rc4Drop(key, Convert.FromBase64String(fields["data"])))
            == "{\"params\":[]}", "request data decrypts");
        Require(fields["signature"] == Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(
            "POST&/miotspec/prop/get&data=" + fields["data"] + "&rc4_hash__=" + fields["rc4_hash__"]
            + "&" + Convert.ToBase64String(key)))), "request signature");
        Require(XiaomiCloud.LocalId("469908966") == "1c023de6", "cloud DID matches LAN DID");
        Require(XiaomiCloud.LocalId("blt.123") == "blt.123", "hub device identity survives");
        var devices = XiaomiCloud.ParseDevices(XiaomiCloudClient.Parse("""
            {"code":0,"result":{"device_info":[
              {"did":"469908966","name":"Bedroom lamp","model":"yeelink.light.bulb1",
               "token":"0123456789abcdef0123456789abcdef","localip":"192.168.31.171","isOnline":true},
              {"did":"blt.123","name":"Temperature","model":"test.sensor","token":"bad",
               "localip":"0.0.0.0","isOnline":false}]}}
            """), "tw");
        Require(devices.Count == 2 && devices[0].Name == "Bedroom lamp" && devices[0].Region == "tw"
            && devices[0].Online && devices[1].Token == "" && devices[1].Address == "", "account device parser");
        foreach (string invalid in new[] { "http://account.xiaomi.com/", "https://evil.example/",
            "https://account.xiaomi.com.evil.example/", "https://account.xiaomi.com:8443/" })
        {
            try { XiaomiCloudClient.OfficialUri(invalid); throw new Exception("Unsafe redirect accepted"); }
            catch (InvalidOperationException) { }
        }

        int polls = 0;
        using (var client = new XiaomiCloudClient(handler: new Handler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/longPolling/loginUrl")
                return Json("&&&START&&&{\"loginUrl\":\"https://sgp.account.xiaomi.com/qr\",\"lp\":\"https://account.xiaomi.com/poll\",\"qr\":\"https://account.xiaomi.com/image\",\"timeout\":180}");
            if (request.RequestUri.AbsolutePath == "/poll")
            {
                if (++polls == 1) return new HttpResponseMessage(HttpStatusCode.RequestTimeout);
                return Json("{\"ssecurity\":\"" + Account.Security + "\",\"userId\":123,\"location\":\"https://sts.api.io.mi.com/sts\"}");
            }
            Require(request.RequestUri.Host == "sts.api.io.mi.com", "exchange remains on official host");
            await Task.CompletedTask;
            HttpResponseMessage response = Json("{}");
            response.Headers.TryAddWithoutValidation("Set-Cookie", "serviceToken=fixture-token; Path=/; Secure; HttpOnly");
            return response;
        })))
        {
            var qr = await client.BeginLoginAsync(true, CancellationToken.None);
            var account = await client.CompleteLoginAsync(qr, "tw", CancellationToken.None);
            Require(account.IsLinked && account.UserId == "123" && account.Region == "tw" && polls == 2,
                "QR approval handles retries and session exchange");
        }

        using (var client = new XiaomiCloudClient(Account, new Handler(async (request, token) =>
        {
            Require(request.RequestUri!.Host == "tw.api.io.mi.com", "regional routing");
            Require(request.Headers.GetValues("Cookie").Single().Contains("serviceToken=fixture-token"), "session cookie");
            var posted = (await request.Content!.ReadAsStringAsync(token)).Split('&').Select(field => field.Split('=', 2))
                .ToDictionary(field => Uri.UnescapeDataString(field[0]),
                    field => Uri.UnescapeDataString(field[1].Replace('+', ' ')));
            byte[] signed = Convert.FromBase64String(XiaomiCloudClient.SignedNonce(Account.Security, posted["_nonce"]));
            string data = Encoding.UTF8.GetString(XiaomiCloudClient.Rc4Drop(signed, Convert.FromBase64String(posted["data"])));
            Require(data.Contains("469908966", StringComparison.Ordinal), "cloud requests use decimal DID");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Convert.ToBase64String(XiaomiCloudClient.Rc4Drop(signed,
                    Encoding.UTF8.GetBytes("{\"code\":0,\"result\":[{\"siid\":2,\"piid\":1,\"code\":0,\"value\":true}]}")))),
            };
        })))
        {
            var result = await client.CallAsync("tw", "/miotspec/prop/get",
                new { @params = new[] { new { did = "469908966", siid = 2, piid = 1 } } }, CancellationToken.None);
            Require(MiioLocal.ParseProperties(result.GetRawText())["miot:2.1"] == "true", "encrypted response and state parser");
        }

        using (var client = new XiaomiCloudClient(Account, new Handler((request, token) =>
            Task.FromResult(Json("{\"code\":-10001}")))))
        {
            try { await client.CallAsync("tw", "/miotspec/prop/get", new { }, CancellationToken.None);
                throw new Exception("Expired account accepted"); }
            catch (XiaomiSignInRequiredException) { }
        }
        Require(!MiioLocal.Accepted("{\"result\":[{\"code\":-704010000}]}"), "rejected property must not show success");
        Require(!MiioLocal.Accepted("{\"result\":{\"code\":-704010000}}"), "rejected cloud action must not show success");
        Require(MiioLocal.Accepted("{\"result\":{\"code\":0}}"), "accepted cloud action");
        Require(MiotSpec.Parse("""
            {"services":[{"iid":2,"description":"Control","actions":[
              {"iid":1,"description":"Start","in":[]},
              {"iid":2,"description":"Configure","in":[1]}]}]}
            """).Count == 1, "actions needing parameters must not be advertised as one-tap controls");

        using (var client = new XiaomiCloudClient(handler: new Handler(async (request, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Json("{}");
        })))
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try { await client.BeginLoginAsync(true, cancellation.Token); throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { }
        }
        // A bulb on a switched socket comes back with a restarted clock, so
        // the remembered reading fails and the handshake has to be said
        // again. A refresh cut off before that retry finishes reports a
        // working bulb as offline, every poll, for ever.
        TimeSpan worstCase = MiioLocal.RememberedWait + MiioLocal.GreetingWait + MiioLocal.AnswerWait;
        if (MiioLocal.RefreshBudget <= worstCase)
        {
            throw new InvalidOperationException(
                $"miIO refresh budget {MiioLocal.RefreshBudget} cannot outlast a stale-clock retry ({worstCase}).");
        }
        Console.WriteLine("PASS Xiaomi protocol, QR lifecycle, routing, device identity and auth checks");
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Xiaomi check failed: " + message);
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
