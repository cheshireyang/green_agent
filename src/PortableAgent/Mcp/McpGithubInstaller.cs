using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using PortableAgent.Core;

namespace PortableAgent.Mcp;

public sealed class GithubRepoRef
{
    public required string Owner { get; init; }
    public required string Repo { get; init; }
    public string Ref { get; init; } = "main";
    public string? Subdir { get; init; }
    public string Url => $"https://github.com/{Owner}/{Repo}";
}

public static class McpGithubInstaller
{
    public static bool TryParse(string input, out GithubRepoRef repoRef)
    {
        repoRef = null!;
        input = input.Trim().TrimEnd('/');
        // owner/repo
        var simple = Regex.Match(input, @"^([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)$");
        if (simple.Success)
        {
            repoRef = new GithubRepoRef
            {
                Owner = simple.Groups[1].Value,
                Repo = simple.Groups[2].Value
            };
            return true;
        }

        // https://github.com/owner/repo[/tree/ref[/subdir]]
        var m = Regex.Match(input,
            @"^https?://github\.com/(?<owner>[A-Za-z0-9_.-]+)/(?<repo>[A-Za-z0-9_.-]+)(?:/tree/(?<ref>[^/]+)(?:/(?<subdir>.*))?)?",
            RegexOptions.IgnoreCase);
        if (!m.Success) return false;

        repoRef = new GithubRepoRef
        {
            Owner = m.Groups["owner"].Value,
            Repo = m.Groups["repo"].Value.Replace(".git", "", StringComparison.OrdinalIgnoreCase),
            Ref = m.Groups["ref"].Success ? m.Groups["ref"].Value : "main",
            Subdir = m.Groups["subdir"].Success ? m.Groups["subdir"].Value : null
        };
        return true;
    }

    public static async Task<(string installDir, McpServerConfig config, string notes)> InstallAsync(
        AgentPaths paths,
        GithubRepoRef repo,
        string serverName,
        string? preferredRef,
        CancellationToken ct)
    {
        var gitRef = string.IsNullOrWhiteSpace(preferredRef) ? repo.Ref : preferredRef!;
        var dest = Path.Combine(paths.McpDir, serverName);
        if (Directory.Exists(dest))
        {
            Directory.Delete(dest, true);
        }

        Directory.CreateDirectory(paths.McpDir);
        var tempZip = Path.Combine(Path.GetTempPath(), $"mcp-{serverName}-{Guid.NewGuid():N}.zip");
        var tempExtract = Path.Combine(Path.GetTempPath(), $"mcp-ex-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempExtract);

        try
        {
            var zipUrl = $"https://codeload.github.com/{repo.Owner}/{repo.Repo}/zip/refs/heads/{gitRef}";
            // try heads then tags then commit-ish via archive API
            using var http = new HttpClient();
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PortableAgentPRO/1.0");
            http.Timeout = TimeSpan.FromMinutes(3);

            byte[] bytes;
            try
            {
                bytes = await http.GetByteArrayAsync(zipUrl, ct).ConfigureAwait(false);
            }
            catch
            {
                zipUrl = $"https://codeload.github.com/{repo.Owner}/{repo.Repo}/zip/refs/tags/{gitRef}";
                try
                {
                    bytes = await http.GetByteArrayAsync(zipUrl, ct).ConfigureAwait(false);
                }
                catch
                {
                    zipUrl = $"https://codeload.github.com/{repo.Owner}/{repo.Repo}/zip/{gitRef}";
                    bytes = await http.GetByteArrayAsync(zipUrl, ct).ConfigureAwait(false);
                }
            }

            if (bytes.Length > 80 * 1024 * 1024)
            {
                throw new InvalidOperationException("Download exceeds 80MB safety limit.");
            }

            await File.WriteAllBytesAsync(tempZip, bytes, ct).ConfigureAwait(false);
            ZipFile.ExtractToDirectory(tempZip, tempExtract);

            // GitHub zip has a single top-level folder.
            var top = Directory.GetDirectories(tempExtract).FirstOrDefault()
                      ?? throw new InvalidOperationException("Empty archive.");
            var sourceRoot = top;
            if (!string.IsNullOrWhiteSpace(repo.Subdir))
            {
                sourceRoot = Path.Combine(top, repo.Subdir.Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(sourceRoot))
                {
                    throw new InvalidOperationException($"Subdir not found in repo: {repo.Subdir}");
                }
            }

            CopyDirectory(sourceRoot, dest);
            EnsureUnderMcpDir(paths, dest);

            var detect = await DetectLaunchAsync(dest, paths, ct).ConfigureAwait(false);
            var config = new McpServerConfig
            {
                Enabled = true,
                Transport = "stdio",
                Command = detect.Command,
                Args = detect.Args,
                Cwd = detect.Cwd,
                Env = detect.Env,
                Source = new McpSourceInfo
                {
                    Type = "github",
                    Url = repo.Url,
                    Ref = gitRef,
                    InstalledPath = Path.GetRelativePath(paths.Root, dest).Replace('\\', '/'),
                    InstalledAt = DateTime.UtcNow.ToString("o")
                }
            };

            return (dest, config, detect.Notes);
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { /* ignore */ }
            try { if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, true); } catch { /* ignore */ }
        }
    }

    private static void EnsureUnderMcpDir(AgentPaths paths, string dest)
    {
        var full = Path.GetFullPath(dest);
        var mcp = Path.GetFullPath(paths.McpDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(mcp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(paths.McpDir), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Install path escaped mcp sandbox.");
        }
    }

    private sealed class DetectResult
    {
        public string Command { get; init; } = "";
        public List<string> Args { get; init; } = new();
        public string? Cwd { get; init; }
        public Dictionary<string, string> Env { get; init; } = new();
        public string Notes { get; init; } = "";
    }

    private static async Task<DetectResult> DetectLaunchAsync(string installDir, AgentPaths paths, CancellationToken ct)
    {
        // 1) package.json
        var packageJson = Path.Combine(installDir, "package.json");
        if (File.Exists(packageJson))
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(packageJson, ct).ConfigureAwait(false));
            var root = doc.RootElement;
            var name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
            var hasMcpSdk = HasDep(root, "@modelcontextprotocol/sdk") || HasDep(root, "@modelcontextprotocol/server");
            var notes = new List<string> { "Detected Node/npm project." };

            if (!HasBinary("node") && !HasBinary("npx"))
            {
                notes.Add("WARNING: node/npx not found on PATH. Install Node.js to run this server.");
            }

            // Prefer published package name via npx if looks like a package
            if (!string.IsNullOrWhiteSpace(name) && name!.StartsWith("@") && hasMcpSdk)
            {
                return new DetectResult
                {
                    Command = "npx",
                    Args = new List<string> { "-y", name },
                    Notes = string.Join(" ", notes) + " Launch via npx package name."
                };
            }

            // local install
            if (HasBinary("npm"))
            {
                notes.Add("Running npm install...");
                var (code, output) = await RunAsync("npm", new[] { "install", "--ignore-scripts=false" }, installDir, 300, ct).ConfigureAwait(false);
                if (code != 0) notes.Add("npm install failed: " + Truncate(output, 500));
            }
            else
            {
                notes.Add("npm not found; skipped dependency install.");
            }

            // bin field
            if (root.TryGetProperty("bin", out var bin))
            {
                string? binPath = null;
                if (bin.ValueKind == JsonValueKind.String) binPath = bin.GetString();
                else if (bin.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in bin.EnumerateObject())
                    {
                        binPath = p.Value.GetString();
                        break;
                    }
                }

                if (!string.IsNullOrWhiteSpace(binPath))
                {
                    var fullBin = Path.Combine(installDir, binPath!.Replace('/', Path.DirectorySeparatorChar));
                    return new DetectResult
                    {
                        Command = "node",
                        Args = new List<string> { fullBin },
                        Cwd = installDir,
                        Notes = string.Join(" ", notes) + " Using package.json bin."
                    };
                }
            }

            var main = root.TryGetProperty("main", out var mainEl) ? mainEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(main))
            {
                var fullMain = Path.Combine(installDir, main!.Replace('/', Path.DirectorySeparatorChar));
                return new DetectResult
                {
                    Command = "node",
                    Args = new List<string> { fullMain },
                    Cwd = installDir,
                    Notes = string.Join(" ", notes) + " Using package.json main."
                };
            }

            // common entrypoints
            foreach (var candidate in new[] { "dist/index.js", "build/index.js", "index.js", "src/index.js" })
            {
                var full = Path.Combine(installDir, candidate.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full))
                {
                    return new DetectResult
                    {
                        Command = "node",
                        Args = new List<string> { full },
                        Cwd = installDir,
                        Notes = string.Join(" ", notes) + $" Using {candidate}."
                    };
                }
            }

            return new DetectResult
            {
                Command = "npx",
                Args = new List<string> { "-y", name ?? "unknown-package" },
                Cwd = installDir,
                Notes = string.Join(" ", notes) + " Fallback npx; may need manual command."
            };
        }

        // 2) python
        if (File.Exists(Path.Combine(installDir, "pyproject.toml")) ||
            File.Exists(Path.Combine(installDir, "requirements.txt")))
        {
            var notes = "Detected Python project.";
            if (!HasBinary("python") && !HasBinary("python3") && !HasBinary("uvx"))
            {
                notes += " WARNING: python/uvx not found on PATH.";
            }

            // try module name from folder
            var mod = Path.GetFileName(installDir).Replace("-", "_");
            if (HasBinary("uvx"))
            {
                return new DetectResult
                {
                    Command = "uvx",
                    Args = new List<string> { "--from", installDir, mod },
                    Cwd = installDir,
                    Notes = notes + " Suggested uvx (may need adjustment)."
                };
            }

            var py = HasBinary("python") ? "python" : "python3";
            return new DetectResult
            {
                Command = py,
                Args = new List<string> { "-m", mod },
                Cwd = installDir,
                Notes = notes + " Suggested python -m; verify module name."
            };
        }

        // 3) README npx extraction
        foreach (var readme in Directory.GetFiles(installDir, "README*", SearchOption.TopDirectoryOnly))
        {
            var text = await File.ReadAllTextAsync(readme, ct).ConfigureAwait(false);
            var m = Regex.Match(text, @"npx\s+(?:-y\s+)?(@?[A-Za-z0-9_./-]+(?:@[A-Za-z0-9_./-]+)?)");
            if (m.Success)
            {
                return new DetectResult
                {
                    Command = "npx",
                    Args = new List<string> { "-y", m.Groups[1].Value },
                    Notes = "Extracted npx command from README."
                };
            }
        }

        // 4) .csproj
        var csproj = Directory.GetFiles(installDir, "*.csproj", SearchOption.AllDirectories).FirstOrDefault();
        if (csproj is not null && HasBinary("dotnet"))
        {
            return new DetectResult
            {
                Command = "dotnet",
                Args = new List<string> { "run", "--project", csproj },
                Cwd = Path.GetDirectoryName(csproj),
                Notes = "Detected .NET project; using dotnet run."
            };
        }

        throw new InvalidOperationException(
            "Could not auto-detect how to launch this MCP server. " +
            "Files installed under mcp\\; edit config\\mcp.json command/args manually.");
    }

    private static bool HasDep(JsonElement root, string name)
    {
        foreach (var section in new[] { "dependencies", "devDependencies", "optionalDependencies", "peerDependencies" })
        {
            if (root.TryGetProperty(section, out var deps) && deps.ValueKind == JsonValueKind.Object)
            {
                if (deps.EnumerateObject().Any(p => p.Name.Contains(name, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
        }
        return false;
    }

    private static bool HasBinary(string name)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "where.exe",
                Arguments = name,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            p.WaitForExit(3000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(int code, string output)> RunAsync(string file, IEnumerable<string> args, string cwd, int timeoutSec, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = file,
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {file}");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            await p.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch
        {
            try { p.Kill(true); } catch { /* ignore */ }
            return (-1, "timeout");
        }

        return (p.ExitCode, (await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false)));
    }

    private static void CopyDirectory(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(dest, Path.GetRelativePath(src, dir)));
        }
        foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(dest, Path.GetRelativePath(src, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "...";
}
