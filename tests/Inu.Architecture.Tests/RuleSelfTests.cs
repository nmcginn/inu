namespace Inu.Architecture.Tests;

/// <summary>
/// Proves the metadata reader sees what the rules look for, so a rule can't pass simply
/// because it was reading nothing. Uses this test assembly, which does all the things Core may not.
/// </summary>
public sealed class RuleSelfTests
{
    // Deliberately mutable: the reader must report it.
    private static int s_counter;

    private static int Counter { get; set; }

    [Fact]
    public void The_reader_sees_console_use_ambient_clock_reads_and_static_mutable_fields()
    {
        // Referenced here so they appear in this assembly's metadata.
        TextWriter unused = Console.Out;
        var now = DateTime.UtcNow;
        s_counter++;
        Counter++;
        Assert.NotNull(unused);
        Assert.NotEqual(default, now);

        var self = AssemblyMetadata.Load("Inu.Architecture.Tests");

        Assert.Contains("System.Console", self.AssemblyReferences);
        Assert.Contains("System.Console", self.TypeReferences);
        Assert.Contains("System.DateTime::get_UtcNow", self.MemberReferences);
        Assert.Contains("Inu.Architecture.Tests.RuleSelfTests::s_counter", self.StaticMutableFields);
        Assert.Contains("Inu.Architecture.Tests.RuleSelfTests::<Counter>k__BackingField", self.StaticMutableFields);
    }

    [Fact]
    public void The_reader_sees_which_type_uses_the_filesystem_including_from_lambdas_and_async_methods()
    {
        Func<string, bool> exists = Directory.Exists;
        Assert.True(exists(AppContext.BaseDirectory));

        var self = AssemblyMetadata.Load("Inu.Architecture.Tests");

        // AssemblyMetadata.Load opens the file with File.OpenRead.
        Assert.Contains(new TypeUsage("Inu.Architecture.Tests.AssemblyMetadata", "System.IO.File"), self.TypeUsages);
        // From inside a lambda's closure and an async state machine, attributed to the type that wrote them.
        Assert.Contains(new TypeUsage("Inu.Architecture.Tests.RuleSelfTests", "System.IO.Directory"), self.TypeUsages);
        Assert.Contains(new TypeUsage("Inu.Architecture.Tests.RuleSelfTests", "System.IO.FileInfo"), self.TypeUsages);
        Assert.DoesNotContain(self.TypeUsages, u => u.User.Contains('+', StringComparison.Ordinal));
    }

    // Never called; it only has to compile into an async state machine that uses FileInfo.
    private static async Task<long> SizeLaterAsync(string path)
    {
        await Task.Yield();
        return new FileInfo(path).Length;
    }

    [Fact]
    public void The_reader_ignores_compiler_generated_lambda_caches()
    {
        Func<int, int> twice = x => x * 2;
        Assert.Equal(4, twice(2));

        var self = AssemblyMetadata.Load("Inu.Architecture.Tests");

        Assert.DoesNotContain(self.StaticMutableFields, f => f.Contains("<>c", StringComparison.Ordinal));
    }

    [Fact]
    public void The_framework_set_contains_the_core_library_and_not_the_app_assemblies()
    {
        Assert.Contains("System.Runtime", AssemblyMetadata.FrameworkAssemblyNames);
        Assert.Contains("System.Console", AssemblyMetadata.FrameworkAssemblyNames);
        Assert.DoesNotContain("Avalonia.Base", AssemblyMetadata.FrameworkAssemblyNames);
        Assert.DoesNotContain("Inu.Core", AssemblyMetadata.FrameworkAssemblyNames);
    }
}
