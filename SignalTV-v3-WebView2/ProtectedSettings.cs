using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SignalTV;

// The Windows user's DPAPI keys protect app settings. The non-secret purpose
// binds each blob to its setting, including the two separate update choices.
internal static class ProtectedSettings
{
    private static ReadOnlySpan<byte> Header => "DinboxTV\0\x01"u8;
    private const int Limit = 256 * 1024;
    private static byte[] Purpose(string file) =>
        Encoding.UTF8.GetBytes("DinboxTV/settings/1/" + Path.GetFileName(file).ToLowerInvariant());

    private static byte[] Load(string file)
    {
        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > Limit + 4096) throw new InvalidDataException("Oversized setting.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    internal static byte[] Read(string file)
    {
        var bytes = Load(file);
        if (!bytes.AsSpan().StartsWith(Header)) throw new InvalidDataException("Unprotected setting.");
        try
        {
            return ProtectedData.Unprotect(bytes[Header.Length..], Purpose(file), DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException e)
        {
            throw new InvalidDataException("Windows could not open this setting.", e);
        }
    }

    internal static void Write(string file, byte[] data, bool overwrite = true)
    {
        if (data.Length > Limit) throw new IOException("Oversized setting.");
        byte[] encrypted;
        try
        {
            var purpose = Purpose(file);
            encrypted = ProtectedData.Protect(data, purpose, DataProtectionScope.CurrentUser);
            // Check the new value before replacing any existing profile data.
            var check = ProtectedData.Unprotect(encrypted, purpose, DataProtectionScope.CurrentUser);
            try
            {
                if (!check.AsSpan().SequenceEqual(data)) throw new IOException("Setting verification failed.");
            }
            finally { CryptographicOperations.ZeroMemory(check); }
        }
        catch (CryptographicException e)
        {
            throw new IOException("Windows could not protect this setting.", e);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Header);
                stream.Write(encrypted);
                stream.Flush(true);
            }
            File.Move(temp, file, overwrite);
        }
        finally { File.Delete(temp); }
    }

    // Only the initial upgrade accepts the old formats. Never interpret an
    // unreadable encrypted setting as plaintext. A partial upgrade is resumable.
    internal static void Migrate(string folder)
    {
        using var gate = new Mutex(false, @"Local\DinboxTV.Settings.v1");
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("Settings are busy.");
        }
        catch (AbandonedMutexException) { /* Continue an interrupted upgrade. */ }
        try
        {
            string marker = Path.Combine(folder, "settings.v1");
            if (File.Exists(marker))
            {
                if (!Read(marker).AsSpan().SequenceEqual("complete"u8))
                    throw new InvalidDataException("Invalid settings marker.");
                return;
            }
            string[] names = ["device.id", "viewing.json", "http-fallback.setting",
                "updates-standalone.json", "updates-installed.json",
                "device-id.txt", "eurosport-4k.choice", "prima-4k.choice"];
            foreach (string name in names)
            {
                string file = Path.Combine(folder, name);
                if (!File.Exists(file)) continue;
                byte[] legacy = Load(file);
                try
                {
                    if (legacy.AsSpan().StartsWith(Header))
                    {
                        CryptographicOperations.ZeroMemory(Read(file));
                        continue;
                    }
                    if (name == "device.id" && !SignalIdentity.ValidId(Encoding.UTF8.GetString(legacy)))
                        throw new InvalidDataException("Invalid existing device ID.");
                    Write(file, legacy);
                }
                finally { CryptographicOperations.ZeroMemory(legacy); }
            }
            string old = Path.Combine(folder, "adaptive-off.setting");
            if (File.Exists(old))
            {
                Write(Path.Combine(folder, "adaptive.setting"), "off"u8.ToArray());
                File.Delete(old);
            }
            Write(marker, "complete"u8.ToArray());
        }
        finally { gate.ReleaseMutex(); }
    }
}
