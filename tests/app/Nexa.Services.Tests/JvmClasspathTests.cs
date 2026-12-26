using System.IO.Compression;
using Nexa.Jvm.Host;
using Nexa.Services.Minecraft.Launch;
using Nexa.Services.Minecraft.ModLoaders;
using Nexa.Services.Minecraft.Process;

namespace Nexa.Services.Tests;

internal static partial class Program
{
    private const string ClasspathPrefixKey = "NEXA_JVM_CLASSPATH_PREFIX";

    private static void JvmClasspathManifestPreservesLocalOrder()
    {
        const string option = "-Djava.class.path=";
        string root = CreateTempDirectory();
        try
        {
            string directory = Directory.CreateDirectory(Path.Combine(root, "依赖 🌏 目录 #42")).FullName;
            string jar = Path.Combine(root, "类库 🌏 100%.jar");
            string plain = Path.Combine(root, "已有 类库.jar");
            string wildcard = Path.Combine(directory, "*");
            string original = string.Join(Path.PathSeparator, plain, directory, jar, "", plain, directory, wildcard);
            List<string> options = [option + plain, "-Ddisplay=玩家🌏", option + original];
            string[] paths;
            using (var manifest = JvmClasspathManifest.Prepare(options))
            {
                AssertTrue(manifest is not null);
                AssertEqual(original, manifest!.Original);
                AssertEqual(option + plain, options[0]);
                AssertEqual("-Ddisplay=玩家🌏", options[1]);
                paths = options[2][option.Length..].Split(Path.PathSeparator);
                AssertEqual(6, paths.Length);
                AssertEqual(plain, paths[0]);
                AssertEqual("", paths[2]);
                AssertEqual(plain, paths[3]);
                AssertEqual(wildcard, paths[5]);
                string[] urls = ManifestUrls(paths[1]);
                AssertEqual(2, urls.Length);
                AssertTrue(urls[0].Contains("%F0%9F%8C%8F", StringComparison.Ordinal));
                AssertTrue(urls[0].Contains("%23", StringComparison.Ordinal));
                AssertTrue(urls[0].EndsWith('/'));
                AssertEqual(directory, Path.TrimEndingDirectorySeparator(new Uri(urls[0]).LocalPath));
                AssertEqual(jar, new Uri(urls[1]).LocalPath);
                AssertEqual(urls[0], ManifestUrls(paths[4]).Single());
            }
            AssertFalse(File.Exists(paths[1]) || File.Exists(paths[4]));
            AssertTrue(JvmClasspathManifest.Prepare([option + directory, option + plain]) is null);
            if (OperatingSystem.IsWindows())
                AssertTrue(JvmClasspathManifest.Prepare([option + @"\\remote-fixture\🌏\a.jar"]) is null);
        }
        finally { Directory.Delete(root, true); }

        static string[] ManifestUrls(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var entry = archive.Entries.Single();
            AssertEqual("META-INF/MANIFEST.MF", entry.FullName);
            using var reader = new StreamReader(entry.Open());
            string text = reader.ReadToEnd();
            AssertTrue(text.Split("\r\n").All(static line => line.Length <= 72));
            AssertTrue(text.All(char.IsAscii));
            return text.Replace("\r\n ", "", StringComparison.Ordinal)
                .Split("\r\n")[1]["Class-Path: ".Length..].Split(' ');
        }
    }

    private static int ReceiveClasspathLeaseFixture(string mode)
    {
        var prefix = JvmClasspathManifest.ConsumeLease();
        if (prefix is null || Environment.GetEnvironmentVariable(ClasspathPrefixKey) is not null) return 20;
        var options = new List<string> { "-Djava.class.path=库 🌏.jar" };
        var manifest = JvmClasspathManifest.Prepare(options, prefix);
        if (manifest is null) return 21;
        using var retainedByJdk = new FileStream(prefix + "-0.jar", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        manifest.Dispose();
        if (!File.Exists(prefix + "-0.jar")) return 22;
        if (mode == "keep")
            foreach (string path in ClasspathLeaseOtherPaths(prefix)) File.WriteAllText(path, "keep");
        return 0;
    }

    private static string[] ClasspathLeaseOtherPaths(string prefix) =>
        [prefix + "-x.jar", prefix + "-01.jar", Path.Combine(Path.GetDirectoryName(prefix)!, "other.jar")];

    private static async ValueTask JvmClasspathLeaseFollowsProcess()
    {
        if (!OperatingSystem.IsWindows()) return;
        string executable = Path.Combine(AppContext.BaseDirectory, "Nexa.Services.Tests.exe");
        MinecraftLaunchPlan plan = new("java", Path.GetTempPath(), ["-cp", "库 🌏.jar", "fixture.Unicode", "reap"],
            ["库 🌏.jar"], [], new MinecraftModLoaderDescriptor(MinecraftModLoaderKind.Vanilla, null, "fixture.Unicode", []))
        { MainClassIndex = 2 };
        await using var service = new MinecraftProcessService(jvmHostExecutable: executable);
        foreach (string mode in new[] { "reap", "keep" })
        {
            var session = await service.StartAsync(plan with { Arguments = ["-cp", "库 🌏.jar", "fixture.Unicode", mode] }, "lease-" + mode);
            string prefix = session.Process.StartInfo.Environment[ClasspathPrefixKey]!;
            string directory = Path.GetDirectoryName(prefix)!;
            AssertTrue(Path.GetFileName(directory).StartsWith("nexa-classpath-", StringComparison.Ordinal));
            AssertTrue(Guid.TryParseExact(Path.GetFileName(prefix), "N", out _));
            AssertEqual(0, await session.WaitForExitAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15)));
            for (int attempt = 0; attempt < 200 &&
                (File.Exists(prefix + "-0.jar") || File.Exists(prefix) || mode == "reap" && Directory.Exists(directory)); attempt++)
                await Task.Delay(20);
            AssertFalse(File.Exists(prefix + "-0.jar") || File.Exists(prefix));
            if (mode == "keep")
            {
                foreach (string path in ClasspathLeaseOtherPaths(prefix))
                {
                    AssertEqual("keep", File.ReadAllText(path));
                    File.Delete(path);
                }
                Directory.Delete(directory, false);
            }
            AssertFalse(Directory.Exists(directory));
        }

        var port = new RecordingArgumentPort();
        await using var failed = new MinecraftProcessService(port, jvmHostExecutable: executable);
        try { await failed.StartAsync(plan, "launch-fails"); throw new InvalidOperationException("Expected launch failure."); }
        catch (IOException error) when (error.Message == "recording-port-stop") { }
        string failedPrefix = port.StartInfo!.Environment[ClasspathPrefixKey]!;
        AssertFalse(Directory.Exists(Path.GetDirectoryName(failedPrefix)!));
    }
}
