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
                using (var sha = SHA256.Create())
                {
                    if (BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "") != expected) return 2;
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
                    backup = Path.Combine(stage, "previous.exe");
                    File.Replace(package, target, backup);
                }
                using (var app = Start(target, ""))
                {
                    if (!setup && app.WaitForExit(4000) && app.ExitCode != 0) throw new IOException();
                }
                if (backup != null) TryDelete(backup);
                return 0;
            }
        }
        catch
        {
            if (!closed) return 4;
            try
            {
                if (backup != null && File.Exists(backup))
                {
                    if (File.Exists(target)) File.Replace(backup, target, null);
                    else File.Move(backup, target);
                }
                using (Start(target, "")) { }
                Warn("The update did not finish. Dinbox TV has reopened. Please try again later.");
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
