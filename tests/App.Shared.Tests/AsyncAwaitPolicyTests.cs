using FluentAssertions;

namespace App.Shared.Tests;

/// <summary>
///     The app awaits without <c>ConfigureAwait</c>. The shared services run in Blazor and MAUI,
///     where a continuation must stay on the renderer or UI context, and the server has no
///     synchronization context to escape. One rule is easier to review than a per-layer split.
///     This guard fails when a call comes back.
/// </summary>
public sealed class AsyncAwaitPolicyTests
{
    [Fact]
    public void Source_awaits_without_ConfigureAwait()
    {
        var root = RepoRoot();
        var offenders = new List<string>();
        foreach (var file in SourceFiles(root))
        {
            var lineNumber = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;
                if (line.Contains("ConfigureAwait", StringComparison.Ordinal))
                {
                    offenders.Add($"{Path.GetRelativePath(root, file)}:{lineNumber}");
                }
            }
        }

        offenders.Should().BeEmpty("the app awaits without ConfigureAwait");
    }

    private static IEnumerable<string> SourceFiles(string root)
    {
        var directory = Path.Combine(root, "src");
        if (!Directory.Exists(directory))
        {
            yield break;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true
        };
        foreach (var file in Directory.EnumerateFiles(directory, "*", options))
        {
            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                && !file.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            yield return file;
        }
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Habitinator.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not find Habitinator.slnx above the test output.");
    }
}
