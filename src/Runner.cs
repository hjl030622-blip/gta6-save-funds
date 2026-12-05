using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class Runner
{
    private static readonly string Project =
        String.Equals(Path.GetPathRoot(AppDomain.CurrentDomain.BaseDirectory), @"D:\", StringComparison.OrdinalIgnoreCase)
        ? Path.GetDirectoryName(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "worker.cjs")) : @"D:\Codex输出\gtapc\双角色现金工具";
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private static readonly object Gate = new object();
    private static string work;

    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    private static JavaScriptSerializer Json()
    {
        return new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
    }

    private static string RuntimeDirectory()
    {
        lock (Gate) {
            if (work != null) return work;
            string dir = Path.Combine(Project, ".cash-runtime-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                using (Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("CashPayload"))
                using (var zip = new ZipArchive(payload, ZipArchiveMode.Read)) {
                    foreach (ZipArchiveEntry entry in zip.Entries) {
                        string target = Path.GetFullPath(Path.Combine(dir, entry.FullName));
                        if (!target.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("内置文件路径无效。");
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        using (Stream incoming = entry.Open())
                        using (var dest = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            incoming.CopyTo(dest);
                    }
                }
                work = dir;
                return dir;
            } catch {
                Clean(dir);
                throw;
            }
        }
    }

    private static void Clean(string dir)
    {
        if (dir == null) return;
        string full = Path.GetFullPath(dir);
        string name = Path.GetFileName(full);
        const string prefix = ".cash-runtime-";
        Guid id;
        if (!String.Equals(Path.GetDirectoryName(full), Project, StringComparison.OrdinalIgnoreCase)
            || !name.StartsWith(prefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(name.Substring(prefix.Length), "N", out id)) return;
        if (Directory.Exists(full)) Directory.Delete(full, true);
    }

    public static Dictionary<string, object> Call(string command, Dictionary<string, object> args)
    {
        if (command != "create" && command != "createItem" && command != "restore" && command != "setTestSlot") return RunWorker(command, args);
        // Both the slot and its pin are updated by the same writer, across app windows.
        using (var writer = new Mutex(false, @"Local\GTA6SaveFundsWriter")) {
            try { if (!writer.WaitOne(10000)) throw new InvalidOperationException("另一窗口正在处理存档，请稍后重试。"); }
            catch (AbandonedMutexException) { }
            try { return RunWorker(command, args); }
            finally { writer.ReleaseMutex(); }
        }
    }

    private static Dictionary<string, object> RunWorker(string command, Dictionary<string, object> args)
    {
        string dir = RuntimeDirectory();
        var start = new ProcessStartInfo {
            FileName = Path.Combine(dir, "node.exe"), Arguments = "bootstrap.cjs", WorkingDirectory = dir,
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
        };
        start.EnvironmentVariables.Remove("NODE_PATH");
        start.EnvironmentVariables.Remove("NODE_OPTIONS");
        start.EnvironmentVariables.Remove("NODE_COMPILE_CACHE");
        start.EnvironmentVariables["NODE_DISABLE_COMPILE_CACHE"] = "1";
        start.EnvironmentVariables["GTA6_CASH_HOME"] = AppDomain.CurrentDomain.BaseDirectory;
        start.EnvironmentVariables["TEMP"] = start.EnvironmentVariables["TMP"] = dir;
        var json = Json();
        var request = new Dictionary<string, object> { { "command", command }, { "args", args } };
        byte[] input = Utf8.GetBytes(json.Serialize(request));
        using (var process = Process.Start(start)) {
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            using (Stream pipe = process.StandardInput.BaseStream)
                pipe.Write(input, 0, input.Length);
            process.WaitForExit();
            string output = stdout.GetAwaiter().GetResult();
            string detail = stderr.GetAwaiter().GetResult().Trim();
            Dictionary<string, object> reply = null;
            if (!String.IsNullOrWhiteSpace(output)) {
                try { reply = json.Deserialize<Dictionary<string, object>>(output); }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            object value;
            if (reply != null && reply.TryGetValue("ok", out value) && value is bool) {
                if (!(bool)value && reply.TryGetValue("error", out value))
                    throw new InvalidOperationException(Convert.ToString(value));
                if (process.ExitCode == 0 && reply.TryGetValue("result", out value) && value is Dictionary<string, object>)
                    return (Dictionary<string, object>)value;
            }
            if (detail.Length > 900) detail = detail.Substring(0, 900);
            throw new InvalidOperationException("存档处理程序未返回有效结果。" + (detail.Length == 0 ? "" : "\r\n" + detail));
        }
    }

    private static int RequestFile(string input, string output)
    {
        var json = Json();
        Dictionary<string, object> response;
        int code = 0;
        try {
            var request = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(input, Utf8));
            var answer = Call((string)request["command"], (Dictionary<string, object>)request["args"]);
            response = new Dictionary<string, object> { { "ok", true }, { "result", answer } };
        } catch (Exception ex) {
            response = new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
            code = 1;
        }
        File.WriteAllText(output, json.Serialize(response), Utf8);
        return code;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try {
            if (args.Length != 0) {
                if (args[0] == "--apply-update") return ReleaseUpdater.Apply(args);
                if (args.Length != 3 || args[0] != "--request") return 2;
                return RequestFile(args[1], args[2]);
            }
            SetProcessDPIAware();
            ReleaseUpdater.CleanFinished(Application.ExecutablePath);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new CashForm());
            return 0;
        } catch (Exception ex) {
            if (args.Length == 0) MessageBox.Show(ex.Message, "GTA VI 双角色现金工具",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        } finally {
            try { Clean(work); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
