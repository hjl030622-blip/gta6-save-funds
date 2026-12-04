using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

internal static class ReleaseUpdater
{
    private const string Releases = "https://github.com/hjl030622-blip/gta6-save-funds/releases/";
    private const string Asset = "GTA6.Save.Funds.exe";
    private const string Prefix = ".funds-update-";
    private static readonly Regex StageName = new Regex(@"^\.funds-update-([1-9][0-9]*)-[a-f0-9]{32}$");
    internal static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version;

    private static HttpWebResponse Request(Uri url, string method)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = "GTA6-Save-Funds/" + Current.ToString(3);
        req.Method = method;
        req.AllowAutoRedirect = false;
        req.Timeout = 20000;
        req.ReadWriteTimeout = 45000;
        return (HttpWebResponse)req.GetResponse();
    }

    internal static Version Latest()
    {
        using (var r = Request(new Uri(Releases + "latest"), "HEAD")) {
            Uri tag;
            if ((int)r.StatusCode < 300 || (int)r.StatusCode >= 400 ||
                !Uri.TryCreate(r.ResponseUri, r.Headers["Location"], out tag))
                throw new InvalidDataException("GitHub 未返回正式发布标签。");
            var match = Regex.Match(tag.AbsoluteUri, "^" + Regex.Escape(Releases + "tag/v") + @"(\d+\.\d+\.\d+)$");
            Version version;
            if (!match.Success || !Version.TryParse(match.Groups[1].Value + ".0", out version))
                throw new InvalidDataException("GitHub 返回了无法识别的正式版本号。");
            return version;
        }
    }

    private static HttpWebResponse AssetResponse(Version version, string name)
    {
        Uri url = new Uri(Releases + "download/v" + version.ToString(3) + "/" + name);
        for (int i = 0; i < 5; i++) {
            var r = Request(url, "GET");
            if (r.StatusCode == HttpStatusCode.OK) return r;
            using (r) {
                if ((int)r.StatusCode < 300 || (int)r.StatusCode >= 400 ||
                    !Uri.TryCreate(url, r.Headers["Location"], out url) || url.Scheme != Uri.UriSchemeHttps ||
                    !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                    !(url.Host == "github.com" || url.Host == "release-assets.githubusercontent.com" ||
                      url.Host == "objects.githubusercontent.com" || url.Host == "github-releases.githubusercontent.com"))
                    throw new InvalidDataException("发布附件的下载地址无法核对。");
            }
        }
        throw new InvalidDataException("发布附件重定向过多。");
    }

    private static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }

    private static string Hash(string file)
    {
        using (var stream = File.OpenRead(file))
        using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(stream));
    }

    private static Version ProgramVersion(string path)
    {
        var identity = AssemblyName.GetAssemblyName(path);
        if (identity.Name != Assembly.GetExecutingAssembly().GetName().Name)
            throw new InvalidDataException("文件不是本工具的 Windows 程序。");
        return identity.Version;
    }

    internal static string Stage(string target, Version version, string expected, Stream content)
    {
        if (version <= ProgramVersion(target) || !Regex.IsMatch(expected, "^[a-f0-9]{64}$"))
            throw new InvalidDataException("更新版本或 SHA-256 无效。");
        int pid;
        using (var process = Process.GetCurrentProcess()) pid = process.Id;
        string stage = Path.Combine(Path.GetDirectoryName(target), Prefix + pid + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try {
            File.WriteAllText(Path.Combine(stage, "target.txt"), Path.GetFileName(target));
            string exe = Path.Combine(stage, Asset);
            using (var output = new FileStream(exe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                content.CopyTo(output);
                output.Flush(true);
            }
            if (Hash(exe) != expected) throw new InvalidDataException("下载文件的 SHA-256 与发行校验值不一致。");
            if (ProgramVersion(exe) != version) throw new InvalidDataException("程序版本与发行标签不一致。");
            return stage;
        } catch { RemoveStage(stage); throw; }
    }

    internal static void Install(string target, Version version)
    {
        string oldHash = Hash(target), expected;
        using (var r = AssetResponse(version, "SHA256SUMS.txt"))
        using (var reader = new StreamReader(r.GetResponseStream())) {
            var match = Regex.Match(reader.ReadToEnd().Trim(), @"^([A-Fa-f0-9]{64}) [ *]GTA6\.Save\.Funds\.exe$");
            if (!match.Success) throw new InvalidDataException("发行校验文件中没有匹配的 Windows 程序。");
            expected = match.Groups[1].Value.ToLowerInvariant();
        }
        string stage;
        using (var r = AssetResponse(version, Asset))
        using (var stream = r.GetResponseStream()) stage = Stage(target, version, expected, stream);
        try {
            using (Process.Start(new ProcessStartInfo(Path.Combine(stage, Asset), "--apply-update " + oldHash + " " + expected)
                { UseShellExecute = false, WorkingDirectory = stage })) { }
        } catch { RemoveStage(stage); throw; }
    }

    private static bool IsStage(string path, out int owner)
    {
        owner = 0;
        var m = StageName.Match(Path.GetFileName(path));
        return m.Success && Int32.TryParse(m.Groups[1].Value, out owner) && Directory.Exists(path) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    }

    private static bool RemoveStage(string stage)
    {
        try {
            int owner;
            if (!IsStage(stage, out owner)) return false;
            // The running installer keeps the first file locked until it exits.
            foreach (var file in new[] { Asset, "install.tmp", "finished", "target.txt" }) File.Delete(Path.Combine(stage, file));
            Directory.Delete(stage, false);
            return true;
        } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
    }

    private static bool OwnerExited(int pid, int waitMs)
    {
        try { using (var p = Process.GetProcessById(pid)) return p.WaitForExit(waitMs); }
        catch (ArgumentException) { return true; }
    }

    internal static void CleanFinished(string target)
    {
        try {
            foreach (string dir in Directory.GetDirectories(Path.GetDirectoryName(target), Prefix + "*")) {
                int pid;
                if (!IsStage(dir, out pid) || !File.Exists(Path.Combine(dir, "target.txt")) ||
                    !String.Equals(File.ReadAllText(Path.Combine(dir, "target.txt")), Path.GetFileName(target), StringComparison.OrdinalIgnoreCase)) continue;
                bool done = File.Exists(Path.Combine(dir, "finished"));
                if (!done && !OwnerExited(pid, 0)) continue;
                for (int i = 0; i < (done ? 20 : 1); i++) {
                    if (RemoveStage(dir)) break;
                    Thread.Sleep(100);
                }
            }
        } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (System.ComponentModel.Win32Exception) { }
    }

    // Only the verified candidate in a sibling staging folder may replace this installation.
    internal static int Apply(string[] args)
    {
        string self = Application.ExecutablePath, stage = Path.GetDirectoryName(self);
        int owner;
        if (args.Length != 3 || Path.GetFileName(self) != Asset || !IsStage(stage, out owner) ||
            !Regex.IsMatch(args[1], "^[a-f0-9]{64}$") || !Regex.IsMatch(args[2], "^[a-f0-9]{64}$")) return 2;
        string leaf = File.ReadAllText(Path.Combine(stage, "target.txt"));
        if (Path.GetFileName(leaf) != leaf || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !String.Equals(Path.GetExtension(leaf), ".exe", StringComparison.OrdinalIgnoreCase)) return 2;
        string target = Path.Combine(Path.GetDirectoryName(stage), leaf);
        string error = null;
        try {
            if (Hash(self) != args[2]) throw new InvalidDataException("安装程序的 SHA-256 已变化。");
            if (!OwnerExited(owner, 60000)) throw new IOException("原窗口仍在运行。");
            string lockName;
            using (var sha = SHA256.Create()) lockName = @"Local\GTA6Funds-" + Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(target.ToUpperInvariant())));
            using (var gate = new Mutex(false, lockName)) {
                try { if (!gate.WaitOne(0)) throw new IOException("另一份更新正在运行。"); }
                catch (AbandonedMutexException) { }
                try {
                    string existing = Hash(target);
                    if (existing != args[2]) {
                        if (existing != args[1] || ProgramVersion(target) >= Current)
                            throw new IOException("原程序版本已变化，请重新检查更新。");
                        string swap = Path.Combine(stage, "install.tmp");
                        File.Copy(self, swap);
                        if (Hash(swap) != args[2]) throw new InvalidDataException("安装前 SHA-256 校验失败。");
                        File.Replace(swap, target, null);
                    }
                } finally { gate.ReleaseMutex(); }
            }
        } catch (Exception ex) { error = ex.Message; }
        try { File.WriteAllText(Path.Combine(stage, "finished"), ""); } catch (IOException) { }
        try {
            ProgramVersion(target);
            string live = Hash(target);
            if (live != args[1] && live != args[2]) throw new IOException("原路径下的程序已被替换。");
            var start = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target) };
            if (error != null) start.EnvironmentVariables["GTA6_FUNDS_UPDATE_ERROR"] = error;
            using (Process.Start(start)) { }
        } catch (Exception ex) {
            MessageBox.Show((error == null ? "更新已安装，请从原位置启动程序。" : "更新未完成。" + error) +
                "\r\n" + ex.Message, "GTA VI 存档资金工具", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }
        return error == null ? 0 : 1;
    }
}
