// Compiled separately against the Windows .NET Framework. This small process
// must outlive the app without loading its bundled player or installed runtime.
#if UPDATE_HELPER
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Forms;

internal static class UpdateHelper
{
    static Process Start(string file, string args)
    {
        return Process.Start(new ProcessStartInfo(file, args) {
            WorkingDirectory = Path.GetDirectoryName(file), UseShellExecute = false });
    }

    static void Warn(string message)
    {
        MessageBox.Show(message, "Dinbox TV update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    // A browser subprocess or a scanner may briefly hold an executable even
    // after its parent exits. Only retry while the original pair is intact.
    static bool Locked(IOException error)
    {
        return error.HResult == unchecked((int)0x80070020) || // sharing violation
               error.HResult == unchecked((int)0x80070021);   // lock violation
    }

    static bool Matches(Stream stream, string expected)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") == expected;
    }

    internal static void ReplaceStandalone(string package, string target, string backup, string expected)
    {
        int[] delays = { 0, 125, 250, 500, 1000, 1500, 2000, 2000, 2000 };
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (attempt > 0) System.Threading.Thread.Sleep(delays[attempt]);
                if (File.Exists(backup) || Directory.Exists(backup) ||
                    (File.GetAttributes(Path.GetDirectoryName(package)) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(package) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException();

                // The previous handle has to close for ReplaceFile. Verify
                // again after every wait, before touching the running copy.
                using (var stream = File.Open(package, FileMode.Open, FileAccess.Read, FileShare.Read))
                    if (!Matches(stream, expected)) throw new InvalidDataException();
                File.Replace(package, target, backup);
                Log("replaced", attempt, 0);
                return;
            }
            catch (IOException error)
            {
                if (!Locked(error) || attempt + 1 >= delays.Length || File.Exists(backup) ||
                    !File.Exists(package) || !File.Exists(target)) throw;
                Log("retry", attempt + 1, error.HResult);
            }
        }
    }

    // Do not write user paths, package URLs or exception messages.
    static void Log(string step, int retries, int code)
    {
        try
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update-health.log");
            File.AppendAllText(path, DateTimeOffset.UtcNow.ToString("o") + " " + step +
                (retries >= 0 ? " retries=" + retries : "") + " code=0x" + code.ToString("X8") + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static int Main()
    {
        bool closed = false, verified = false;
        string target = null, package = null, stage = null, backup = null;
        try
        {
            // Read a private handoff from the running app. Never take a target
            // path, installer command or download URL from the command line.
            int pid = int.Parse(Console.ReadLine());
            var id = Guid.ParseExact(Console.ReadLine(), "N");
            string edition = Console.ReadLine();
            string expected = Console.ReadLine();
            bool setup = edition == "installed";
            if (!setup && edition != "standalone") return 1;
            using (var owner = Process.GetProcessById(pid))
            {
                target = owner.MainModule.FileName;
                string root = Path.GetDirectoryName(target);
                stage = Path.Combine(root, ".dinbox-update-" + id.ToString("N"));
                if ((File.GetAttributes(stage) & FileAttributes.ReparsePoint) != 0) return 1;
                package = Path.Combine(stage, setup ? "DinboxTV-OnlineSetup.exe" : "DinboxTV.exe");
                if ((File.GetAttributes(package) & FileAttributes.ReparsePoint) != 0) return 1;
                if (setup && !String.Equals(Path.GetFileName(target), "DinboxTV.exe",
                    StringComparison.OrdinalIgnoreCase)) return 1;
                using (var file = File.Open(package, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (!Matches(file, expected)) return 2;
                    verified = true;
                    if (!setup)
                    {
                        // The original keeps playing until the new bundle passes.
                        using (var check = Start(package, "--check-bundle"))
                        {
                            if (!check.WaitForExit(150000) || check.ExitCode != 0) return 6;
                        }
                    }
                    Console.WriteLine("ready");
                    Console.Out.Flush();
                    if (Console.ReadLine() != "install" || !owner.WaitForExit(60000)) return 3;
                    closed = true;
                    if (setup)
                    {
                        // Use Inno's normal transaction and rollback. Runtime
                        // downloads and integrity checks precede file installation.
                        string args = "/SP- /SILENT /NORESTART /SUPPRESSMSGBOXES /DIR=\"" + root + "\"";
                        if (Directory.GetFiles(root, "unins*.exe").Length == 0) args += " /PORTABLE=2";
                        using (var install = Start(package, args))
                        {
                            install.WaitForExit();
                            if (install.ExitCode != 0) throw new IOException();
                        }
                    }
                }
                if (!setup)
                {
                    string previous = Path.Combine(stage, "previous-" + Guid.NewGuid().ToString("N") + ".exe");
                    try { ReplaceStandalone(package, target, previous, expected); }
                    catch
                    {
                        // ReplaceFile can move the original before it fails.
                        // Never overwrite an intact target on a rejected update.
                        if (!File.Exists(target) && File.Exists(previous)) File.Move(previous, target);
                        throw;
                    }
                    backup = previous;
                }
                using (var app = Start(target, ""))
                {
                    if (!setup && app.WaitForExit(4000) && app.ExitCode != 0) throw new IOException();
                }
                if (backup != null) TryDelete(backup);
                return 0;
            }
        }
        catch (Exception error)
        {
            Log(closed ? "install-failed" : "prepare-failed", -1, error.HResult);
            if (!closed) return 4;
            try
            {
                if (backup != null && File.Exists(backup))
                {
                    if (File.Exists(target)) File.Replace(backup, target, null);
                    else File.Move(backup, target);
                }
                using (Start(target, "")) { }
                Warn("The update did not finish. Dinbox TV has reopened. Please try again later.\n" +
                    "Error 0x" + error.HResult.ToString("X8"));
            }
            catch { Warn("The update did not finish. Please reopen Dinbox TV or reinstall it from the official GitHub release. Your profile has been kept."); }
            return 5;
        }
        finally
        {
            if (verified)
            {
                TryDelete(package);
                try { Directory.Delete(stage, false); } catch { }
            }
        }
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
#endif
