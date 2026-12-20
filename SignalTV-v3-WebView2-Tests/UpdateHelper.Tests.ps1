# Run on Windows with PowerShell 7. Compile the shipped .NET Framework helper
# alongside the tests so that file locking and ReplaceFile use real Windows IO.
$ErrorActionPreference = 'Stop'
$test = Join-Path $PSScriptRoot ('obj\UpdateChecks-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $test | Out-Null
$helper = Join-Path $PSScriptRoot '..\SignalTV-v3-WebView2\UpdateHelper.cs'
@'
using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Diagnostics;

internal static class UpdateChecks
{
    static void Require(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static void Test(string mode)
    {
        Directory.CreateDirectory(mode);
        var target = Path.Combine(mode,"app.exe");
        var package = Path.Combine(mode,"download.exe");
        var backup = Path.Combine(mode,"previous.exe");
        File.WriteAllText(target, "old");
        File.WriteAllText(package, "new");
        string digest;
        using (var sha = SHA256.Create())
            digest = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(package))).Replace("-", "");

        if (mode == "existing-backup") File.WriteAllText(backup, "keep");
        bool transient = mode == "temporary" || mode == "changed";
        var blocked = transient || mode == "persistent" ?
            File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        var watch = Stopwatch.StartNew();
        Thread release = null;
        if (transient)
        {
            release = new Thread(delegate() {
                Thread.Sleep(250);
                if (mode == "changed") File.WriteAllText(package,"different");
                blocked.Dispose();
            });
            release.Start();
        }
        Exception failure = null;
        try { UpdateHelper.ReplaceStandalone(package, target, backup, digest); }
        catch (Exception error) { failure = error; }
        finally
        {
            if (release != null) release.Join();
            if (blocked != null) blocked.Dispose();
        }
        var original = File.ReadAllText(target) == "old";
        if (mode == "persistent")
            Require(failure is IOException && original && !File.Exists(backup) &&
                watch.ElapsedMilliseconds >= 9000 && watch.ElapsedMilliseconds < 20000,
                "bounded wait leaves original intact");
        else if (mode == "changed")
            Require(failure is InvalidDataException && original && !File.Exists(backup),
                "reject changed package during retry");
        else if (mode == "existing-backup")
            Require(failure is InvalidDataException && original && File.ReadAllText(backup) == "keep",
                "preserve existing backup");
        else
            Require(failure == null && File.ReadAllText(target) == "new" &&
                File.ReadAllText(backup) == "old" && !File.Exists(package), mode + " replacement");
    }
    static void Main()
    {
        foreach (var mode in new[] {"normal","temporary","changed","existing-backup","persistent"}) Test(mode);
    }
}
'@ | Set-Content "$test\Checks.cs" -Encoding utf8NoBOM
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /define:UPDATE_HELPER /main:UpdateChecks /reference:System.Windows.Forms.dll "/out:$test\Checks.exe" "$test\Checks.cs" $helper
if ($LASTEXITCODE) { throw 'Update test build failed' }
Push-Location $test
try {
    & .\Checks.exe
    if ($LASTEXITCODE) { throw 'Update test failed' }
} finally { Pop-Location }
