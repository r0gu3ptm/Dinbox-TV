using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace SignalTV;

internal static class UpdateHandoff
{
    // A tiny, versioned helper lives outside the installation so it never locks
    // files that Setup must replace. It is extracted from this app, not the web.
    internal static async Task ApplyAsync(Guid id, string hash, bool installed, CancellationToken token)
    {
        using var resource = typeof(UpdateHandoff).Assembly.GetManifestResourceStream("Dinbox.UpdateHelper.exe")
            ?? throw new InvalidOperationException();
        using var bytes = new MemoryStream();
        await resource.CopyToAsync(bytes, token);
        byte[] image = bytes.ToArray();
        var digest = SHA256.HashData(image);
        string folder = Path.Combine(Path.GetDirectoryName(ViewingPreferences.LocalFile)!, "Updates");
        Directory.CreateDirectory(folder);
        string helper = Path.Combine(folder, "Apply-" + Convert.ToHexString(digest) + ".exe");
        if (!File.Exists(helper))
        {
            string temp = helper + "." + id.ToString("N");
            try
            {
                await File.WriteAllBytesAsync(temp, image, token);
                File.Move(temp, helper);
            }
            finally { File.Delete(temp); }
        }
        using var locked = File.Open(helper, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!SHA256.HashData(locked).SequenceEqual(digest)) throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        using var worker = Process.Start(new ProcessStartInfo(helper) {
            WorkingDirectory = folder, UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, CreateNoWindow = true
        }) ?? throw new IOException();
        using var input = worker.StandardInput;
        input.WriteLine(Environment.ProcessId);
        input.WriteLine(id.ToString("N"));
        input.WriteLine(installed ? "installed" : "standalone");
        input.WriteLine(hash);
        input.Flush();
        if (await worker.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromMinutes(4),token) != "ready")
            throw new IOException();
        token.ThrowIfCancellationRequested();
        input.WriteLine("install");
        input.Flush();
    }
}
