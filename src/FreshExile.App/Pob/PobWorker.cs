using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FreshExile.Core;
using Microsoft.Win32;

namespace FreshExile.App;

/// <summary>
/// PoB's calculations for the gear tab: the installed Path of Building, run without its window in a child process
/// ("FreshExile.exe --pob-worker &lt;PoB folder&gt;") — PoB's LuaJIT and its relative paths stay out of the overlay, and
/// a crash there costs the numbers, not the app. One request at a time; the child lives until the app exits (its stdin
/// closes with it).
/// </summary>
public sealed class PobWorker : IDisposable
{
    public const string Arg = "--pob-worker";
    const string Prefix = "@@";
    const string SwapVerb = "swap";
    const string GapVerb = "gap";

    readonly string _pobDir;
    readonly SemaphoreSlim _gate = new(1, 1);
    Process? _proc;
    bool _broken;

    PobWorker(string pobDir) => _pobDir = pobDir;

    /// <summary>The worker over the installed PoB, or null when there is none (no numbers then, nothing else changes).</summary>
    public static PobWorker? TryCreate() => FindPob() is { } dir ? new PobWorker(dir) : null;

    /// <summary>
    /// Path of Building Community (PoE 1) from its installer's uninstall entry; a folder without its LuaJIT and its
    /// calculation modules does not count.
    /// </summary>
    public static string? FindPob()
    {
        const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var path in new[] { Uninstall, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
            {
                try
                {
                    using var key = hive.OpenSubKey(path);
                    if (key == null) continue;
                    foreach (var name in key.GetSubKeyNames())
                    {
                        using var app = key.OpenSubKey(name);
                        // the PoE 2 edition is another program with another engine
                        if (app?.GetValue("DisplayName") as string != "Path of Building Community") continue;
                        if ((app.GetValue("InstallLocation") as string)?.Trim().Trim('"') is { Length: > 0 } dir && IsPob(dir)) return dir;
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        return null;
    }

    static bool IsPob(string dir) =>
        File.Exists(Path.Combine(dir, "lua51.dll")) && File.Exists(Path.Combine(dir, "Launch.lua"))
        && File.Exists(Path.Combine(dir, "Modules", "Calcs.lua"));

    /// <summary>
    /// Each worn item's share of the build's DPS and EHP on PoB's own numbers; null when PoB fails on it. The first
    /// call waits for PoB to start (a few seconds).
    /// </summary>
    public async Task<BuildWeights?> WeightsAsync(string xml, CancellationToken ct = default) =>
        await AskAsync(B64(xml), TimeSpan.FromSeconds(60), ct) is { } a ? PobWeights.Parse(a) : null;

    /// <summary>
    /// Items put into the build one at a time, each in the place where it gains most (<see cref="SwapGain"/>):
    /// the copied text of an item ("T:…") or the trade's item JSON ("J:…"). No items: the build's own numbers. Null
    /// when PoB fails on the build.
    /// </summary>
    public async Task<PobSwap?> SwapAsync(string xml, IReadOnlyList<string> items, CancellationToken ct = default) =>
        await AskAsync(SwapVerb + " " + B64(xml) + string.Concat(items.Select(i => " " + B64(i))), TimeSpan.FromSeconds(120), ct) is { } a
            ? PobSwap.Parse(a, items.Count)
            : null;

    /// <summary>
    /// The stage's build in the character's items (slot, PoB item text), and each of the stage's items put into that;
    /// null when PoB fails on it.
    /// </summary>
    public async Task<PobGap?> GapAsync(string xml, IReadOnlyList<(string Slot, string Text)> items, CancellationToken ct = default) =>
        await AskAsync(GapVerb + " " + B64(xml) + string.Concat(items.Select(i => " " + B64(i.Slot + "\t" + i.Text))), TimeSpan.FromSeconds(180), ct) is { } a
            ? PobGap.Parse(a)
            : null;

    /// <summary>
    /// A build or an item for the worker, line ends made "\n": a build kept with "\r\r\n" in its item texts had PoB read
    /// each mod line with a "\r" on its end, and miss some (the same gear counted 6.7M instead of 8.3M DPS).
    /// </summary>
    static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s.Replace("\r\n", "\n").Replace('\r', '\n')));

    /// <summary>One request line, one answer; null (logged) when PoB fails or does not answer in time.</summary>
    async Task<string?> AskAsync(string line, TimeSpan timeout, CancellationToken ct)
    {
        if (_broken) return null;
        await _gate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            var proc = await EnsureStartedAsync();
            if (proc == null) return null;
            await proc.StandardInput.WriteLineAsync(line);
            await proc.StandardInput.FlushAsync();
            var answer = await ReadAnswerAsync(proc, timeout);
            if (answer == null) { Stop(); return null; }
            if (answer.StartsWith("error ", StringComparison.Ordinal)) { Log.Write("pob: " + answer[6..]); return null; }
            return answer;
        }
        finally { _gate.Release(); }
    }

    async Task<Process?> EnsureStartedAsync()
    {
        if (_proc is { HasExited: false }) return _proc;
        if (Environment.ProcessPath is not { } exe) return null;
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = _pobDir,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add(Arg);
        psi.ArgumentList.Add(_pobDir);
        var sw = Stopwatch.StartNew();
        Process proc;
        try { proc = Process.Start(psi)!; }
        catch (Exception ex) { Log.Write("pob: worker did not start: " + ex.Message); _broken = true; return null; }
        proc.ErrorDataReceived += (_, _) => { };
        proc.BeginErrorReadLine();
        _proc = proc;
        var ready = await ReadAnswerAsync(proc, TimeSpan.FromSeconds(60));
        if (ready != "ready")
        {
            // PoB itself does not start (a newer PoB the stubs do not cover, a broken install): not tried again this run
            Log.Write("pob: worker not ready: " + (ready ?? "no answer"));
            _broken = true;
            Stop();
            return null;
        }
        Log.Write($"pob: worker ready in {sw.ElapsedMilliseconds} ms");
        return proc;
    }

    /// <summary>The next "@@…" line: anything else on the child's stdout is not ours.</summary>
    static async Task<string?> ReadAnswerAsync(Process proc, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            while (true)
            {
                var line = await proc.StandardOutput.ReadLineAsync(cts.Token);
                if (line == null) return null;
                if (line.StartsWith(Prefix, StringComparison.Ordinal)) return line[Prefix.Length..];
            }
        }
        catch (OperationCanceledException) { return null; }
    }

    void Stop()
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(); } catch (Exception) { }
        _proc?.Dispose();
        _proc = null;
    }

    public void Dispose() => Stop();

    // ---- the child: PoB's LuaJIT in this process ----

    /// <summary>
    /// The worker's loop: start PoB, say "ready", then one base64 build XML per stdin line → one answer line, until
    /// stdin closes (the app exited).
    /// </summary>
    public static int RunChild(string pobDir)
    {
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Answer(string s) => stdout.WriteLine(Prefix + s.Replace('\n', ' ').Replace('\r', ' '));
        try
        {
            Directory.SetCurrentDirectory(pobDir);
            var lib = NativeLibrary.Load(Path.Combine(pobDir, "lua51.dll"));
            NativeLibrary.SetDllImportResolver(typeof(PobWorker).Assembly,
                (name, _, _) => name == "lua51" ? lib : IntPtr.Zero);
            var L = Lua.luaL_newstate();
            Lua.luaL_openlibs(L);
            if (Lua.Run(L, Resource("SimpleGraphicStubs.lua"), "stubs") is { } e1) { Answer("error " + e1); return 1; }
            if (Lua.Run(L, Resource("Weights.lua"), "weights") is { } e2) { Answer("error " + e2); return 1; }
            Answer("ready");

            using var stdin = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
            while (stdin.ReadLine() is { } line)
            {
                // "<base64 xml>" → the weights; "swap <base64 xml> <base64 item>…" → the items put into the build;
                // "gap <base64 stage> <base64 slot⇥item text>…" → the character's gear in the stage
                var parts = line.Trim().Split(' ');
                var fn = parts[0] switch { SwapVerb => "FX_Swap", GapVerb => "FX_Gap", _ => "FX_Weights" };
                var swap = fn != "FX_Weights";
                string payload;
                try
                {
                    payload = string.Join('\x1e', parts.Skip(swap ? 1 : 0).Select(p => Encoding.UTF8.GetString(Convert.FromBase64String(p))));
                }
                catch (FormatException) { Answer("error bad request"); continue; }
                Answer(Lua.Call(L, fn, payload, out var result) is { } err ? "error " + err : result);
            }
            return 0;
        }
        catch (Exception ex) { Answer("error " + ex.Message); return 1; }
    }

    static string Resource(string name)
    {
        using var s = typeof(PobWorker).Assembly.GetManifestResourceStream("Pob." + name)
            ?? throw new InvalidOperationException("missing resource " + name);
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    /// <summary>The few calls of LuaJIT's C API the worker needs.</summary>
    static class Lua
    {
        const int GlobalsIndex = -10002; // LUA_GLOBALSINDEX in Lua 5.1 / LuaJIT

        [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr luaL_newstate();
        [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] public static extern void luaL_openlibs(IntPtr L);
        [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] static extern int luaL_loadbuffer(IntPtr L, byte[] buff, nuint size, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] static extern int lua_pcall(IntPtr L, int nargs, int nresults, int errfunc);
        [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr lua_tolstring(IntPtr L, int index, out nuint len);
        [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] static extern void lua_settop(IntPtr L, int index);
        [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] static extern void lua_getfield(IntPtr L, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string k);
        [DllImport("lua51", CallingConvention = CallingConvention.Cdecl)] static extern void lua_pushlstring(IntPtr L, byte[] s, nuint len);

        /// <summary>Runs a chunk; the error text, or null when it went through.</summary>
        public static string? Run(IntPtr L, string code, string name)
        {
            var bytes = Encoding.UTF8.GetBytes(code);
            var err = luaL_loadbuffer(L, bytes, (nuint)bytes.Length, name) != 0 || lua_pcall(L, 0, 0, 0) != 0 ? Top(L) : null;
            lua_settop(L, 0);
            return err;
        }

        /// <summary>A global function on one string; its string result, or the error text.</summary>
        public static string? Call(IntPtr L, string fn, string arg, out string result)
        {
            lua_getfield(L, GlobalsIndex, fn);
            var bytes = Encoding.UTF8.GetBytes(arg);
            lua_pushlstring(L, bytes, (nuint)bytes.Length);
            string? err = null;
            result = "";
            if (lua_pcall(L, 1, 1, 0) != 0) err = Top(L);
            else result = Top(L);
            lua_settop(L, 0);
            return err;
        }

        static string Top(IntPtr L)
        {
            var p = lua_tolstring(L, -1, out var n);
            return p == IntPtr.Zero ? "(nil)" : Marshal.PtrToStringUTF8(p, (int)n);
        }
    }
}
