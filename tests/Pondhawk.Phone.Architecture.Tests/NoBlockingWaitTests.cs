// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Text.RegularExpressions;

namespace Pondhawk.Phone.Architecture.Tests;

/// <summary>Nothing in the packages blocks a thread to wait for a task.</summary>
/// <remarks>
/// In the browser everything runs on one thread. A blocking wait there holds the very thread the awaited work needs,
/// and the page stops. A test cannot show this: on a server the library's <c>ConfigureAwait(false)</c> lets the work
/// finish on another thread. So the source itself is checked, by pattern: a property named Result that is not a
/// task's passes when it is not read as a whole statement's value.
/// </remarks>
public sealed partial class NoBlockingWaitTests
{
    [Fact]
    public void No_package_blocks_on_a_task()
    {
        var source = Path.Combine(ProjectGraph.RepositoryRoot().FullName, "src");
        var separator = Path.DirectorySeparatorChar;
        var offenders = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .SelectMany(file => File.ReadAllLines(file)
                .Select((line, index) => (line, index))
                .Where(entry => !entry.line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Blocking().IsMatch(entry.line))
                .Select(entry => $"{Path.GetRelativePath(source, file)}:{entry.index + 1}: {entry.line.Trim()}"))
            .ToArray();

        offenders.ShouldBeEmpty("await instead: in the browser a blocking wait stops the page");
    }

    [Theory]
    [InlineData("task.Wait();")]
    [InlineData("var x = task.Result;")]
    [InlineData("task.GetAwaiter().GetResult();")]
    [InlineData("Thread.Sleep(10);")]
    [InlineData("Task.WaitAll(tasks);")]
    public void The_rule_finds_each_kind_of_blocking_wait(string line) => Blocking().IsMatch(line).ShouldBeTrue();

    [Theory]
    [InlineData("if (message.Result.Accepted)")]
    [InlineData("await task.WaitAsync(token);")]
    [InlineData("operation.OnAccepted?.Invoke(message.Result);")]
    public void The_rule_leaves_what_does_not_block(string line) => Blocking().IsMatch(line).ShouldBeFalse();

    [GeneratedRegex(@"\.Wait\(|\.Result\s*;|GetAwaiter\(\)\.GetResult\(|Thread\.Sleep\(|Task\.Wait(All|Any)\(")]
    private static partial Regex Blocking();
}
