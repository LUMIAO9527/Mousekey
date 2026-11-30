using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mousekey.Compact;
using Mousekey.Core;
using Microsoft.Win32;

namespace Mousekey.Windows.Tests;

internal static class UpdateChecks
{
    private static readonly byte[] Sample=Encoding.UTF8.GetBytes("Mousekey portable release");
    private static readonly string Digest="sha256:"+Convert.ToHexString(SHA256.HashData(Sample)).ToLowerInvariant();

    private sealed class Reply(Func<HttpRequestMessage,HttpResponseMessage> send):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel)=>
            Task.FromResult(send(req));
    }

    private static HttpResponseMessage Release(string version,string? hash=null,string? url=null,bool prerelease=false)
    {
        string tag="v"+version;
        var asset=new {name=GitHubUpdates.AssetName, size=Sample.Length, digest=hash ?? Digest,
            browser_download_url=url ?? $"https://github.com/{GitHubUpdates.Repository}/releases/download/{tag}/Mousekey.exe"};
        return new(HttpStatusCode.OK) { Content=JsonContent(new {tag_name=tag, draft=false, prerelease, assets=new[]{asset}}) };
    }

    private static StringContent JsonContent(object body)=>new(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json");
    internal static GitHubUpdates CurrentFeed()=>new(new HttpClient(new Reply(_=>Release(GitHubUpdates.Current.ToString(3)))));

    internal static async Task<int> Run()
    {
        var dir=Path.Combine(Environment.GetEnvironmentVariable("MOUSEKEY_TEST_ARTIFACTS")!,"updates");
        Directory.CreateDirectory(dir);
        int passed=0;
        void Check(bool value,string name)
        { if (!value) throw new InvalidOperationException(name); passed++; Console.WriteLine("PASS "+name); }
        HttpResponseMessage Next(HttpRequestMessage req)=>Release("9.10.2");
        Func<HttpRequestMessage,HttpResponseMessage> respond=Next;
        using var http=new HttpClient(new Reply(req=>respond(req)));
        var client=new GitHubUpdates(http);
        async Task<bool> Rejected(Func<Task> action)
        { try { await action(); return false; } catch (InvalidDataException) { return true; } }
        try
        {
            respond=req=>{
                Check(req.RequestUri?.AbsoluteUri==$"https://api.github.com/repos/{GitHubUpdates.Repository}/releases/latest" &&
                    req.Headers.UserAgent.Any() && req.Headers.Authorization==null,"checks the project's public latest release");
                return Next(req);
            };
            var candidate=await client.CheckAsync(default) ?? throw new Exception("missing release");
            Check(candidate.Version==new Version(9,10,2) && candidate.Sha256==Digest[7..],"reads numeric version, asset size and GitHub digest");
            foreach (var bad in new[]{Release("8.0.1",hash:"md5:123"),Release("8.0.1",url:"https://example.org/app.exe"),Release("8.0.1",prerelease:true)})
            { respond=_=>bad; Check(await Rejected(()=>client.CheckAsync(default)),"declines incomplete or unrelated release metadata"); }
            respond=_=>new(HttpStatusCode.NotFound);
            Check(await client.CheckAsync(default)==null,"an unpublished feed is distinct from a current release");
            byte[] bytes=Sample;
            respond=_=>new(HttpStatusCode.OK) {Content=new ByteArrayContent(bytes)};
            string target=Path.Combine(dir,"verified.bin");
            if (File.Exists(target)) File.Delete(target);
            await client.DownloadAsync(candidate,target,new Progress<int>(),default);
            Check(File.ReadAllBytes(target).SequenceEqual(Sample),"downloads the exact release bytes");
            foreach (var damaged in new[]{Sample[..^1],new byte[Sample.Length],new byte[Sample.Length+1]})
            {
                bytes=damaged;
                string test=Path.Combine(dir,Guid.NewGuid()+".bin");
                try { Check(await Rejected(()=>client.DownloadAsync(candidate,test,new Progress<int>(),default)),"rejects a truncated, substituted or oversized download"); }
                finally { File.Delete(test); }
            }
            respond=_=>new(HttpStatusCode.Forbidden);
            bool limited=false;
            try { await client.CheckAsync(default); } catch (HttpRequestException ex) { limited=ex.StatusCode==HttpStatusCode.Forbidden; }
            Check(limited,"rate limiting is reported as a failed check");
            string registry=@"Software\Mousekey-fixture-"+Guid.NewGuid().ToString("N");
            try
            {
                using var key=Registry.CurrentUser.CreateSubKey(registry);
                string legacy=Path.Combine(dir,"HoldSpeak"), current=Path.Combine(dir,"Mousekey");
                var newLogin=new WindowsLoginItem(Path.Combine(current,"Mousekey.exe"),Path.Combine(current,"data"),registry);
                newLogin.MigratePreviousName();
                Check(!newLogin.IsEnabled(),"a disabled login item stays disabled");
                foreach(string oldFolder in new[]{legacy,current})
                {
                    key.SetValue("HoldSpeak",new WindowsLoginItem(Path.Combine(oldFolder,"HoldSpeak.exe"),Path.Combine(oldFolder,"data")).Command);
                    newLogin.MigratePreviousName();
                    Check(newLogin.IsEnabled() && key.GetValue("HoldSpeak")==null,"keeps startup when the app or its folder is renamed");
                    newLogin.SetEnabled(false);
                }
                key.SetValue("HoldSpeak","a different portable installation");
                newLogin.MigratePreviousName();
                Check(!newLogin.IsEnabled() && (string?)key.GetValue("HoldSpeak")=="a different portable installation","recognizes the registered installation by its full command");
            }
            finally {Registry.CurrentUser.DeleteSubKeyTree(registry,false);}
            Console.WriteLine($"Update checks {passed} passed, 0 failed");return 0;
        }
        catch(Exception ex){ Console.WriteLine($"Update checks {passed} passed, 1 failed: {ex}");return 1; }
    }
}
