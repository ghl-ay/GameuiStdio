using System.Net;
using System.Net.Http;
using System.Text.Json;
using GameUIStudio.Host;
using GameUIStudio.Host.Services;
using Microsoft.Win32;
using Xunit;

namespace GameUIStudio.Host.Tests;

public sealed class ComfyUiServiceTests
{
    [Fact]
    public void LocateSupportsDesktopLayout()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "standalone-env", "python.exe"), "");
        File.WriteAllText(Path.Combine(temp.Path, "ComfyUI", "main.py"), "");
        var config = new HostConfig { ComfyUiRoot = temp.Path };

        var found = ComfyUiService.Locate(config);

        Assert.EndsWith("python.exe", found.PythonExecutable, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("main.py", found.MainScript, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LocatePrefersDesktopVirtualEnvironmentWithTorch()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "standalone-env", "python.exe"), "");
        File.WriteAllText(Path.Combine(temp.Path, "ComfyUI", "main.py"), "");
        var venv = Path.Combine(temp.Path, "ComfyUI", ".venv");
        Directory.CreateDirectory(Path.Combine(venv, "Scripts"));
        Directory.CreateDirectory(Path.Combine(venv, "Lib", "site-packages", "torch"));
        File.WriteAllText(Path.Combine(venv, "Scripts", "python.exe"), "");
        File.WriteAllText(Path.Combine(venv, "Lib", "site-packages", "torch", "__init__.py"), "");

        var found = ComfyUiService.Locate(new HostConfig { ComfyUiRoot = temp.Path });

        Assert.Contains(Path.Combine(".venv", "Scripts"), found.PythonExecutable);
    }

    [Fact]
    public void BuildArgumentsSwitchesListenAddress()
    {
        var installation = new ComfyUiInstallation("C:\\Comfy", "C:\\Comfy\\python.exe", "C:\\Comfy\\main.py", "C:\\Comfy");
        var local = new HostConfig { ListenMode = ListenMode.Local, ComfyUiPort = 8188, ExtraArguments = "--enable-manager" };
        var lan = new HostConfig { ListenMode = ListenMode.Lan, ComfyUiPort = 9000 };

        Assert.Contains("127.0.0.1", ComfyUiService.BuildArguments(local, installation));
        Assert.Contains("--enable-manager", ComfyUiService.BuildArguments(local, installation));
        Assert.Contains("0.0.0.0", ComfyUiService.BuildArguments(lan, installation));
        Assert.Contains("9000", ComfyUiService.BuildArguments(lan, installation));
    }

    [Fact]
    public void SplitArgumentsHandlesQuotes()
    {
        var parts = ComfyUiService.SplitArguments("--foo \"bar baz\" --flag");
        Assert.Equal(new[] { "--foo", "bar baz", "--flag" }, parts);
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "studio-test-" + Guid.NewGuid().ToString("N"));
        public TempDirectory()
        {
            Directory.CreateDirectory(System.IO.Path.Combine(Path, "standalone-env"));
            Directory.CreateDirectory(System.IO.Path.Combine(Path, "ComfyUI"));
        }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

public sealed class StartupRegistrationServiceTests
{
    [Theory]
    [InlineData("--background", true)]
    [InlineData("--BACKGROUND", true)]
    [InlineData("background", false)]
    [InlineData("--background=false", false)]
    public void IsBackgroundLaunchRecognizesOnlyExactFlag(string argument, bool expected)
    {
        Assert.Equal(expected, StartupRegistrationService.IsBackgroundLaunch(new[] { "GameUIStudioHost.exe", argument }));
    }

    [Fact]
    public void BuildCommandQuotesExecutableAndAddsBackgroundFlag()
    {
        var path = Path.Combine(Path.GetTempPath(), "Game UI Studio", "GameUIStudioHost.exe");

        var command = StartupRegistrationService.BuildCommand(path);

        Assert.Equal($"\"{Path.GetFullPath(path)}\" --background", command);
        Assert.True(StartupRegistrationService.CommandTargetsExecutable(command, path));
        Assert.True(StartupRegistrationService.HasBackgroundArgument(command));
    }

    [Fact]
    public void ExtractExecutablePathHandlesQuotedPathWithSpaces()
    {
        const string command = "\"C:\\Program Files\\Game UI Studio\\GameUIStudioHost.exe\" --background";

        Assert.Equal(@"C:\Program Files\Game UI Studio\GameUIStudioHost.exe", StartupRegistrationService.ExtractExecutablePath(command));
    }

    [Fact]
    public void CommandTargetsExecutableRejectsStalePath()
    {
        const string command = "\"C:\\Old\\GameUIStudioHost.exe\" --background";

        Assert.False(StartupRegistrationService.CommandTargetsExecutable(
            command,
            @"C:\New\GameUIStudioHost.exe"));
    }

    [Fact]
    public void SetEnabledWritesAndRemovesRegistryValue()
    {
        var testKey = $@"Software\GameUIStudio.Tests.{Guid.NewGuid():N}";
        var executable = Path.Combine(Path.GetTempPath(), "Game UI Studio", "GameUIStudioHost.exe");
        try
        {
            var service = new StartupRegistrationService(testKey);

            service.SetEnabled(true, executable);
            Assert.True(service.IsRegistered());
            Assert.True(service.IsCurrentExecutableRegistered(executable));
            Assert.Equal(StartupRegistrationService.BuildCommand(executable), service.GetCommand());

            service.SetEnabled(false, executable);
            Assert.False(service.IsRegistered());
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testKey, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void RepairIfNeededUpdatesMovedExecutablePath()
    {
        var testKey = $@"Software\GameUIStudio.Tests.{Guid.NewGuid():N}";
        var oldExecutable = Path.Combine(Path.GetTempPath(), "Old", "GameUIStudioHost.exe");
        var newExecutable = Path.Combine(Path.GetTempPath(), "New", "GameUIStudioHost.exe");
        try
        {
            var service = new StartupRegistrationService(testKey);
            service.SetEnabled(true, oldExecutable);

            Assert.True(service.RepairIfNeeded(newExecutable));
            Assert.True(service.IsCurrentExecutableRegistered(newExecutable));
            Assert.False(service.RepairIfNeeded(newExecutable));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testKey, throwOnMissingSubKey: false);
        }
    }
}

public sealed class WorkflowInstallerTests
{
    [Fact]
    public void CopiesWorkflowsAndBacksUpExistingFiles()
    {
        using var source = new TempDirectory();
        using var root = new TempDirectory();
        File.WriteAllText(System.IO.Path.Combine(source.Path, "qwen21_t2i.json"), "new-t2i");
        File.WriteAllText(System.IO.Path.Combine(source.Path, "qwen21_image_edit.json"), "new-edit");
        File.WriteAllText(System.IO.Path.Combine(source.Path, "other-ignored.json"), "ignored");
        var target = System.IO.Path.Combine(root.Path, "ComfyUI", "user", "default", "workflows");
        Directory.CreateDirectory(target);
        File.WriteAllText(System.IO.Path.Combine(target, "qwen21_t2i.json"), "old");

        var result = new WorkflowInstaller().Install(root.Path, source.Path);

        Assert.Equal(2, result.Copied);
        Assert.Equal(1, result.BackedUp);
        Assert.Equal("new-t2i", File.ReadAllText(System.IO.Path.Combine(target, "qwen21_t2i.json")));
        Assert.Equal("new-edit", File.ReadAllText(System.IO.Path.Combine(target, "qwen21_image_edit.json")));
        Assert.False(File.Exists(System.IO.Path.Combine(target, "other-ignored.json")));
    }
}

public sealed class ClientPromptTests
{
    [Fact]
    public void PromptContainsPinnedUrlAndChecksum()
    {
        var entry = new CatalogEntry
        {
            Platform = "macos-arm64",
            Label = "macOS Apple Silicon",
            Archive = "client.zip",
            Sha256 = new string('a', 64),
        };
        var prompt = new ClientPromptBuilder().Build(entry, "codex", "http://192.168.1.10:8188", "http://192.168.1.10:8190/abc", "http://192.168.1.10:8191");
        Assert.DoesNotContain("--mcp-token", prompt.Text);
        Assert.Contains("--studio-url 'http://192.168.1.10:8191'", prompt.Text);
        Assert.Contains("--sync-url 'http://192.168.1.10:8190/abc'", prompt.Text);
        Assert.Contains("bash install.sh --client codex", prompt.Text);
        Assert.Contains("http://192.168.1.10:8190/abc/files/client.zip", prompt.Text);
        Assert.Contains(new string('a', 64), prompt.Text);
    }
}

public sealed class DistributionServerTests
{
    [Fact]
    public async Task ServesPagePromptAndCatalog()
    {
        using var temp = new TempDirectory();
        File.WriteAllBytes(System.IO.Path.Combine(temp.Path, "client.zip"), new byte[] { 1, 2, 3 });
        var catalog = new CatalogDocument
        {
            SchemaVersion = 1,
            ProductVersion = "0.1.0",
            Entries = new Dictionary<string, CatalogEntry>
            {
                ["windows-x64"] = new CatalogEntry
                {
                    Platform = "windows-x64",
                    Label = "Windows x64",
                    MinimumOs = "10",
                    Archive = "client.zip",
                    Sha256 = new string('b', 64),
                    Clients = new List<string> { "codex", "cursor" },
                },
            },
        };
        File.WriteAllText(System.IO.Path.Combine(temp.Path, "catalog.json"), JsonSerializer.Serialize(catalog));
        Directory.CreateDirectory(System.IO.Path.Combine(temp.Path, "sync", "skills"));
        File.WriteAllText(
            System.IO.Path.Combine(temp.Path, "sync", "manifest.json"),
            JsonSerializer.Serialize(new { schema_version = 1, product_version = "0.1.0", skills = new { } }));
        File.WriteAllBytes(System.IO.Path.Combine(temp.Path, "sync", "skills", "game-ui-comfyui.zip"), new byte[] { 4, 5, 6 });
        var server = new ClientDistributionServer();
        var port = FreePort();
        await server.StartAsync(IPAddress.Loopback, port, temp.Path, "127.0.0.1", 8188, new string('a', 24));
        try
        {
            Assert.Equal(new string('a', 24), server.Token);
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/{server.Token}/") };
            var page = await client.GetStringAsync("");
            var prompt = await client.GetStringAsync("prompt?platform=windows-x64&client=codex&host=http%3A%2F%2F127.0.0.1%3A8188");
            var body = await client.GetByteArrayAsync("files/client.zip");
            var syncManifest = await client.GetStringAsync("sync/manifest.json");
            var syncArchive = await client.GetByteArrayAsync("sync/skills/game-ui-comfyui.zip");
            var traversal = await client.GetAsync("files/%2e%2e%2fcatalog.json");
            Assert.Contains("Game UI Studio", page);
            Assert.Contains("--client codex", prompt);
            Assert.Equal(new byte[] { 1, 2, 3 }, body);
            Assert.Contains("schema_version", syncManifest);
            Assert.Equal(new byte[] { 4, 5, 6 }, syncArchive);
            Assert.Contains(traversal.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.NotFound });
        }
        finally
        {
            await server.DisposeAsync();
        }
    }

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "studio-test-" + Guid.NewGuid().ToString("N"));
        public TempDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

public sealed class TempDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "studio-test-" + Guid.NewGuid().ToString("N"));
    public TempDirectory() => Directory.CreateDirectory(Path);
    public void Dispose() => Directory.Delete(Path, recursive: true);
}

