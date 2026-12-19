using System.Diagnostics;
using System.Text.Json;
using San9.Application;
using San9.Application.Persistence;

namespace San9.Headless.Tests;

public abstract class HeadlessTestDirectory : IDisposable
{
    protected readonly string _directory = Path.Combine(Path.GetTempPath(), "san9-host-" + Guid.NewGuid().ToString("N"));

    protected HeadlessTestDirectory() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Path.GetDirectoryName(Path.GetFullPath(_directory)) != Path.TrimEndingDirectorySeparator(Path.GetTempPath()))
            throw new InvalidOperationException("Unsafe test cleanup path.");
        Directory.Delete(_directory, recursive: true);
    }

    protected string FilePath(string name) => Path.Combine(_directory, name);
    protected SessionSnapshot ReadSession(string name) => StrictJson.Deserialize<SaveEnvelope>(File.ReadAllBytes(FilePath(name))).Session;

    protected string Install(string project)
    {
        string folder = FilePath("user/mods/" + project);
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "samples", project, "mod.json"), Path.Combine(folder, "mod.json"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, project + ".dll"), Path.Combine(folder, project + ".dll"));
        return folder;
    }

    protected static (int Code, JsonElement Report, string Errors) RunHost(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = HeadlessHost.Run(args, output, error);
        using var document = JsonDocument.Parse(output.ToString());
        return (code, document.RootElement.Clone(), error.ToString());
    }

    protected static async Task<(int Code, JsonElement Report, string Errors)> RunProcess(params string[] args)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "San9Remake.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string assembly = Path.Combine(root.FullName, "src", "San9.Headless", "bin", configuration, "net10.0", "San9.Headless.dll");
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(assembly);
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(entireProcessTree: true); throw; }
        string output = await stdout;
        string errors = await stderr;
        using var document = JsonDocument.Parse(output);
        return (process.ExitCode, document.RootElement.Clone(), errors);
    }
}
