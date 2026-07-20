using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PortableAgent.Core;

namespace PortableAgent.Evolution;

public sealed class CustomToolManifest
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "draft";
    public int Version { get; set; } = 1;
    public string ScriptFile { get; set; } = "tool.ps1";
    public string ScriptSha256 { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string? VerifiedAt { get; set; }
    public bool LastTestPassed { get; set; }
    public string? LastTestOutput { get; set; }
}

public sealed class EvolutionOutcome
{
    public string Time { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Outcome { get; set; } = "";
    public string Evidence { get; set; } = "";
    public string Lesson { get; set; } = "";
    public double Confidence { get; set; }
}

public sealed class EvolutionStore
{
    private static readonly Regex ToolName = new("^[A-Za-z][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled);
    private readonly AgentPaths _paths;

    public EvolutionStore(AgentPaths paths)
    {
        _paths = paths;
        _paths.EnsureLayout();
    }

    public string CreatePowerShellTool(string name, string description, string script)
    {
        if (!TryNormalizeName(name, out var safeName)) return "Invalid tool name. Use letters, digits, _ or -, starting with a letter.";
        if (string.IsNullOrWhiteSpace(description)) return "Missing tool description.";
        if (string.IsNullOrWhiteSpace(script)) return "Missing PowerShell script.";

        var dir = ToolDirectory(safeName);
        if (Directory.Exists(dir)) return $"Tool already exists: {safeName}. Create a new version with a different name.";

        Directory.CreateDirectory(dir);
        var scriptPath = Path.Combine(dir, "tool.ps1");
        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));
        var manifest = new CustomToolManifest
        {
            Name = safeName,
            Description = description.Trim(),
            Status = "draft",
            Version = 1,
            ScriptSha256 = Sha256(script),
            CreatedAt = DateTime.UtcNow.ToString("o")
        };
        SaveManifest(manifest);
        return $"draft tool created: {safeName}. Verify it with tool_verify before activation.";
    }

    public async Task<string> VerifyToolAsync(string name, string inputJson, CancellationToken ct)
    {
        var manifest = LoadManifest(name, out var error);
        if (manifest is null) return error;
        if (manifest.Status is "retired") return $"Tool is retired: {manifest.Name}. Create a new version instead.";
        if (!IsJsonObject(inputJson)) return "input_json must be a JSON object.";

        var result = await RunScriptAsync(manifest, inputJson, ct).ConfigureAwait(false);
        manifest.VerifiedAt = DateTime.UtcNow.ToString("o");
        manifest.LastTestPassed = result.ExitCode == 0;
        manifest.LastTestOutput = Truncate(result.Text, 2000);
        if (manifest.LastTestPassed) manifest.Status = "verified";
        SaveManifest(manifest);

        return manifest.LastTestPassed
            ? $"tool verified: {manifest.Name}\n{result.Text}"
            : $"tool verification failed: {manifest.Name}\n{result.Text}";
    }

    public string ActivateTool(string name)
    {
        var manifest = LoadManifest(name, out var error);
        if (manifest is null) return error;
        if (!manifest.LastTestPassed || manifest.Status is not "verified")
            return $"Tool must be verified before activation: {manifest.Name}.";
        manifest.Status = "active";
        SaveManifest(manifest);
        return $"tool active: {manifest.Name}";
    }

    public string DeactivateTool(string name)
    {
        var manifest = LoadManifest(name, out var error);
        if (manifest is null) return error;
        if (manifest.Status is not "active" and not "verified") return $"Tool is not active: {manifest.Name}.";
        manifest.Status = "retired";
        SaveManifest(manifest);
        return $"tool retired: {manifest.Name}";
    }

    public async Task<string> RunActiveToolAsync(string name, string inputJson, CancellationToken ct)
    {
        var manifest = LoadManifest(name, out var error);
        if (manifest is null) return error;
        if (manifest.Status is not "active") return $"Tool is not active: {manifest.Name}.";
        if (!IsJsonObject(inputJson)) return "input_json must be a JSON object.";
        var result = await RunScriptAsync(manifest, inputJson, ct).ConfigureAwait(false);
        return result.Text;
    }

    public string ListTools()
    {
        if (!Directory.Exists(_paths.CustomToolsDir)) return "No locally created tools.";
        var rows = new List<string>();
        foreach (var file in Directory.EnumerateFiles(_paths.CustomToolsDir, "manifest.json", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var manifest = JsonSerializer.Deserialize<CustomToolManifest>(File.ReadAllText(file), JsonOptions.Default);
                if (manifest is null) continue;
                rows.Add($"- {manifest.Name}: {manifest.Status}; v{manifest.Version}; tested={manifest.LastTestPassed}; {manifest.Description}");
            }
            catch { /* skip malformed manifests */ }
        }
        return rows.Count == 0 ? "No locally created tools." : string.Join("\n", rows);
    }

    public string RecordOutcome(string subject, string outcome, string evidence, string lesson, double confidence)
    {
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(evidence) || string.IsNullOrWhiteSpace(lesson))
            return "subject, evidence, and lesson are required.";
        var normalizedOutcome = (outcome ?? "").Trim().ToLowerInvariant();
        if (normalizedOutcome is not ("success" or "failure" or "partial"))
            return "outcome must be success, failure, or partial.";

        var record = new EvolutionOutcome
        {
            Time = DateTime.UtcNow.ToString("o"),
            Subject = subject.Trim(),
            Outcome = normalizedOutcome,
            Evidence = evidence.Trim(),
            Lesson = lesson.Trim(),
            Confidence = Math.Clamp(confidence, 0, 1)
        };
        Directory.CreateDirectory(_paths.EvolutionDir);
        File.AppendAllText(_paths.EvolutionOutcomesPath,
            JsonSerializer.Serialize(record, JsonOptions.Compact) + Environment.NewLine,
            new UTF8Encoding(false));
        return $"outcome recorded: {record.Subject} ({record.Outcome})";
    }

    public string ListOutcomes(int max = 20)
    {
        if (!File.Exists(_paths.EvolutionOutcomesPath)) return "No evolution outcomes recorded.";
        var rows = File.ReadLines(_paths.EvolutionOutcomesPath)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .TakeLast(Math.Clamp(max, 1, 100))
            .ToList();
        return rows.Count == 0 ? "No evolution outcomes recorded." : string.Join("\n", rows);
    }

    public string CreatePortableCopy(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return "Missing target_path.";
        var target = Path.GetFullPath(targetPath);
        var root = _paths.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(target, root, StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return "Target path must be outside the current agent root.";
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            return "Target directory must be empty to create a portable copy.";

        Directory.CreateDirectory(target);
        foreach (var name in new[] { "PortableAgent.exe", "McpEchoServer.exe", "README.md", "LICENSE.txt", "VERSION.txt", "start-agent.bat", "configure-api.bat", "health-check.bat", "启动智能体.bat", "配置API.bat", "体检.bat" })
        {
            CopyFileIfPresent(Path.Combine(root, name), Path.Combine(target, name));
        }

        CopyExampleFiles(_paths.ConfigDir, Path.Combine(target, "config"));
        CopyDirectoryIfPresent(_paths.SkillsDir, Path.Combine(target, "skills"));
        CopyFileIfPresent(Path.Combine(_paths.WorkspaceDir, "README.txt"), Path.Combine(target, "workspace", "README.txt"));
        CopyActiveTools(Path.Combine(target, "evolution", "tools"));

        return $"portable copy created: {target}. API configuration, memory, logs, MCP downloads, and outcomes were excluded.";
    }

    private CustomToolManifest? LoadManifest(string name, out string error)
    {
        error = "";
        if (!TryNormalizeName(name, out var safeName))
        {
            error = "Invalid tool name.";
            return null;
        }
        var path = ManifestPath(safeName);
        if (!File.Exists(path))
        {
            error = $"Tool not found: {safeName}.";
            return null;
        }
        try
        {
            var manifest = JsonSerializer.Deserialize<CustomToolManifest>(File.ReadAllText(path), JsonOptions.Default);
            if (manifest is null || manifest.Name != safeName)
            {
                error = $"Invalid tool manifest: {safeName}.";
                return null;
            }
            return manifest;
        }
        catch (Exception ex)
        {
            error = $"Cannot read tool manifest: {ex.Message}";
            return null;
        }
    }

    private async Task<ScriptResult> RunScriptAsync(CustomToolManifest manifest, string inputJson, CancellationToken ct)
    {
        var scriptPath = Path.Combine(ToolDirectory(manifest.Name), manifest.ScriptFile);
        if (!File.Exists(scriptPath)) return new ScriptResult(-1, "Tool script is missing.");
        var source = File.ReadAllText(scriptPath);
        if (!string.Equals(Sha256(source), manifest.ScriptSha256, StringComparison.OrdinalIgnoreCase))
            return new ScriptResult(-1, "Tool script changed after it was registered. Create and verify a new version.");

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            WorkingDirectory = ToolDirectory(manifest.Name),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.Default,
            StandardErrorEncoding = Encoding.Default
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        psi.ArgumentList.Add("-InputJson");
        psi.ArgumentList.Add(inputJson);

        using var process = new Process { StartInfo = psi };
        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch { /* ignore */ }
            return new ScriptResult(-1, "Tool execution timed out after 30 seconds.");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new ScriptResult(process.ExitCode, $"exit_code: {process.ExitCode}\nstdout:\n{stdout}\nstderr:\n{stderr}");
    }

    private void SaveManifest(CustomToolManifest manifest)
    {
        var path = ManifestPath(manifest.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(manifest, JsonOptions.WriteIndented), new UTF8Encoding(false));
    }

    private string ToolDirectory(string safeName) => Path.Combine(_paths.CustomToolsDir, safeName);
    private string ManifestPath(string safeName) => Path.Combine(ToolDirectory(safeName), "manifest.json");

    private static bool TryNormalizeName(string name, out string safeName)
    {
        safeName = (name ?? "").Trim().ToLowerInvariant();
        return ToolName.IsMatch(safeName);
    }

    private static bool IsJsonObject(string value)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(value) ? "{}" : value);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch { return false; }
    }

    private static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "\n...[truncated]";

    private static void CopyFileIfPresent(string source, string destination)
    {
        if (!File.Exists(source)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination, true);
    }

    private static void CopyExampleFiles(string sourceDir, string targetDir)
    {
        if (!Directory.Exists(sourceDir)) return;
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*.example", SearchOption.TopDirectoryOnly))
        {
            CopyFileIfPresent(file, Path.Combine(targetDir, Path.GetFileName(file)));
        }
    }

    private static void CopyDirectoryIfPresent(string source, string target)
    {
        if (!Directory.Exists(source)) return;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            CopyFileIfPresent(file, Path.Combine(target, relative));
        }
    }

    private void CopyActiveTools(string targetToolsDir)
    {
        if (!Directory.Exists(_paths.CustomToolsDir)) return;
        foreach (var manifestPath in Directory.EnumerateFiles(_paths.CustomToolsDir, "manifest.json", SearchOption.AllDirectories))
        {
            try
            {
                var manifest = JsonSerializer.Deserialize<CustomToolManifest>(File.ReadAllText(manifestPath), JsonOptions.Default);
                if (manifest?.Status is not "active") continue;
                CopyDirectoryIfPresent(Path.GetDirectoryName(manifestPath)!, Path.Combine(targetToolsDir, manifest.Name));
            }
            catch { /* skip malformed manifests */ }
        }
    }

    private sealed record ScriptResult(int ExitCode, string Text);
}
