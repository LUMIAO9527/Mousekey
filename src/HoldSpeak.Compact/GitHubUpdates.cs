using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HoldSpeak.Compact;

internal sealed record ReleaseAsset(Version Version, Uri Download, long Size, string Sha256);

internal sealed class GitHubUpdates(HttpClient http)
{
    internal const string Repository = "LUMIAO9527/HoldSpeak";
    internal const string AssetName = "HoldSpeak.exe";
    internal static readonly Version Current = typeof(GitHubUpdates).Assembly.GetName().Version!;
    internal static readonly GitHubUpdates Public = new(new HttpClient { Timeout = TimeSpan.FromSeconds(40) });

    internal async Task<ReleaseAsset?> CheckAsync(CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("HoldSpeak/" + Current.ToString(3));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request,cancel).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false));
        var release = document.RootElement;
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            !tag.StartsWith('v') || !Version.TryParse(tag[1..],out var version) || version.Build < 0 || version.Revision >= 0)
            throw new InvalidDataException("版本信息无效");
        var expected = $"https://github.com/{Repository}/releases/download/{tag}/{AssetName}";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString()!=AssetName) continue;
            long size = asset.GetProperty("size").GetInt64();
            var digest = asset.TryGetProperty("digest",out var d) ? d.GetString() : null;
            if (size is <=0 or >64*1024*1024 || asset.GetProperty("browser_download_url").GetString()!=expected ||
                digest is not { Length:71 } || !digest.StartsWith("sha256:",StringComparison.Ordinal) ||
                !digest[7..].All(Uri.IsHexDigit)) break;
            return new(version,new Uri(expected),size,digest[7..]);
        }
        throw new InvalidDataException("此版本缺少可验证的 Windows 安装包");
    }

    internal async Task DownloadAsync(ReleaseAsset release, string path, IProgress<int> progress, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, release.Download);
        request.Headers.UserAgent.ParseAdd("HoldSpeak/" + Current.ToString(3));
        using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        await using var output = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long total = 0;
        int previous = -1;
        int read;
        while ((read = await input.ReadAsync(buffer,cancel).ConfigureAwait(false)) != 0)
        {
            total += read;
            if (total > release.Size) throw new InvalidDataException("下载校验失败");
            hash.AppendData(buffer,0,read);
            await output.WriteAsync(buffer.AsMemory(0,read),cancel).ConfigureAwait(false);
            int percent = (int)(total*100/release.Size);
            if (percent != previous) { progress.Report(percent); previous=percent; }
        }
        if (total!=release.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("下载校验失败");
    }
}
