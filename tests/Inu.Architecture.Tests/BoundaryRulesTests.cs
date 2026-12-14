namespace Inu.Architecture.Tests;

/// <summary>
/// The boundary rules in docs/ARCHITECTURE.md ("The rule") and decision 4, checked against
/// the compiled assemblies. A failure names every offending reference.
/// </summary>
public sealed class BoundaryRulesTests
{
    private const string Core = "Inu.Core";
    private const string Cli = "inu";
    private const string App = "INU";

    // Third-party (non-framework) assemblies each module may reference. Adding one is a
    // decision with a size and startup cost recorded in docs/DECISIONS.md, and this list is
    // where that decision becomes visible in review.
    private static readonly string[] CoreAllowedPackages =
    [
        "Microsoft.Data.Sqlite", // the history store (decision 48)
    ];
    private static readonly string[] CliAllowedPackages = [Core];

    // UI and terminal assemblies. Core uses none; the CLI none of the UI ones.
    private static readonly string[] UiAssemblyPrefixes = ["Avalonia", "SkiaSharp", "HarfBuzzSharp", "MicroCom", "CommunityToolkit.Mvvm"];

    // Core reaches the clock only through an injected TimeProvider (decision 4).
    private static readonly string[] AmbientClockMembers =
    [
        "System.DateTime::get_Now",
        "System.DateTime::get_UtcNow",
        "System.DateTime::get_Today",
        "System.DateTimeOffset::get_Now",
        "System.DateTimeOffset::get_UtcNow",
    ];

    [Fact]
    public void Core_references_no_UI_assembly()
    {
        var core = AssemblyMetadata.Load(Core);

        AssertNone(core.AssemblyReferences.Where(IsUiAssembly), $"{Core} references a UI assembly");
    }

    [Fact]
    public void Core_does_no_console_IO()
    {
        var core = AssemblyMetadata.Load(Core);

        AssertNone(
            core.AssemblyReferences.Where(a => a == "System.Console")
                .Concat(core.TypeReferences.Where(t => t.StartsWith("System.Console", StringComparison.Ordinal))),
            $"{Core} uses the console; return values and let the front ends print them");
    }

    [Fact]
    public void Core_holds_no_static_mutable_state()
    {
        var core = AssemblyMetadata.Load(Core);

        AssertNone(core.StaticMutableFields, $"{Core} has static fields that are neither readonly nor const");
    }

    [Fact]
    public void Core_reads_the_clock_only_through_an_injected_TimeProvider()
    {
        var core = AssemblyMetadata.Load(Core);

        AssertNone(
            core.MemberReferences.Where(AmbientClockMembers.Contains),
            $"{Core} reads the ambient clock; take a TimeProvider instead");
    }

    [Fact]
    public void Core_references_only_the_framework_and_approved_packages()
    {
        var core = AssemblyMetadata.Load(Core);

        AssertNone(
            core.AssemblyReferences.Where(a => !IsFramework(a) && !CoreAllowedPackages.Contains(a)),
            $"{Core} references an assembly that is not approved (record it in docs/DECISIONS.md, then add it to {nameof(CoreAllowedPackages)})");
    }

    [Fact]
    public void Cli_references_no_UI_assembly()
    {
        var cli = AssemblyMetadata.Load(Cli);

        AssertNone(cli.AssemblyReferences.Where(IsUiAssembly), $"{Cli} references a UI assembly");
    }

    [Fact]
    public void Cli_references_only_Core_the_framework_and_approved_packages()
    {
        var cli = AssemblyMetadata.Load(Cli);

        AssertNone(
            cli.AssemblyReferences.Where(a => !IsFramework(a) && !CliAllowedPackages.Contains(a)),
            $"{Cli} references an assembly that is not approved (record it in docs/DECISIONS.md, then add it to {nameof(CliAllowedPackages)})");
    }

    [Fact]
    public void The_CLI_and_the_GUI_never_reference_each_other()
    {
        var cli = AssemblyMetadata.Load(Cli);
        var app = AssemblyMetadata.Load(App);

        AssertNone(
            cli.AssemblyReferences.Where(a => a == App).Concat(app.AssemblyReferences.Where(a => a == Cli)),
            "The CLI and the GUI reference each other; they meet only in the history store and the `inu open` pipe");
    }

    [Fact]
    public void Core_references_neither_front_end()
    {
        var core = AssemblyMetadata.Load(Core);

        AssertNone(core.AssemblyReferences.Where(a => a is Cli or App), $"{Core} references a front end");
    }

    // Core reaches the disk only through IFileSystem, whose real implementation is the one type
    // allowed to use these (decision 50). The SQLite database is the exception: SQLite opens its
    // own files, given a path.
    private const string FileSystemImplementation = "Inu.Core.Storage.PhysicalFileSystem";

    private static readonly string[] FileSystemTypes =
    [
        "System.IO.File",
        "System.IO.Directory",
        "System.IO.FileInfo",
        "System.IO.DirectoryInfo",
        "System.IO.FileSystemInfo",
        "System.IO.FileStream",
        "System.IO.RandomAccess",
    ];

    [Fact]
    public void Core_touches_the_filesystem_only_inside_its_file_system_abstraction()
    {
        var core = AssemblyMetadata.Load(Core);

        AssertNone(
            core.TypeUsages
                .Where(u => FileSystemTypes.Contains(u.Used) && u.User != FileSystemImplementation)
                .Select(u => $"{u.User} uses {u.Used}"),
            $"{Core} uses the filesystem directly; go through IFileSystem so tests can substitute it");
    }

    [Fact]
    public void Cores_file_system_abstraction_is_where_the_filesystem_is_used()
    {
        // The rule above passes vacuously if the implementation moves or stops using the disk.
        var core = AssemblyMetadata.Load(Core);

        Assert.Contains(new TypeUsage(FileSystemImplementation, "System.IO.File"), core.TypeUsages);
        Assert.Contains(new TypeUsage(FileSystemImplementation, "System.IO.Directory"), core.TypeUsages);
    }

    // The CLI and the GUI talk directly in one place only: the `inu open` pipe, which carries one
    // message type (decision 81). Pipes belong to Core's handoff, so neither front end can open a
    // second channel of its own.
    private const string HandoffNamespace = "Inu.Core.Handoff.";

    private static bool IsPipeType(string type) => type.StartsWith("System.IO.Pipes.", StringComparison.Ordinal);

    [Fact]
    public void Only_Cores_handoff_uses_pipes()
    {
        var core = AssemblyMetadata.Load(Core);
        var cli = AssemblyMetadata.Load(Cli);
        var app = AssemblyMetadata.Load(App);

        AssertNone(
            core.TypeUsages.Where(u => IsPipeType(u.Used) && !u.User.StartsWith(HandoffNamespace, StringComparison.Ordinal)).Select(u => $"{u.User} uses {u.Used}")
                .Concat(cli.TypeUsages.Concat(app.TypeUsages).Where(u => IsPipeType(u.Used)).Select(u => $"{u.User} uses {u.Used}")),
            "Pipes are used outside Inu.Core.Handoff; the inu open handoff is the only channel between the front ends");
    }

    [Fact]
    public void Cores_handoff_is_where_pipes_are_used()
    {
        // The rule above passes vacuously if the handoff moves or stops using pipes.
        var core = AssemblyMetadata.Load(Core);

        Assert.Contains(core.TypeUsages, u => u.User.StartsWith(HandoffNamespace + "OpenListener", StringComparison.Ordinal) && u.Used == "System.IO.Pipes.NamedPipeServerStream");
        Assert.Contains(core.TypeUsages, u => u.User.StartsWith(HandoffNamespace + "OpenClient", StringComparison.Ordinal) && u.Used == "System.IO.Pipes.NamedPipeClientStream");
    }

    // Decision 41: curl's arguments are read in one place, so `inu send` and a curl command pasted
    // into the window mean the same request (decision 138).
    private const string CurlNamespace = "Inu.Core.Curl.";

    private static readonly string[] CurlParserTypes = ["SendArguments", "SendOptionTable", "RequestBuilder", "ShellWords", "CurlPaste"];

    [Fact]
    public void Both_front_ends_read_curls_arguments_with_Cores_one_parser()
    {
        var cli = AssemblyMetadata.Load(Cli);
        var app = AssemblyMetadata.Load(App);

        Assert.Contains(cli.TypeUsages, u => u.Used == CurlNamespace + "SendArguments");
        Assert.Contains(cli.TypeUsages, u => u.Used == CurlNamespace + "RequestBuilder");
        Assert.Contains(app.TypeUsages, u => u.Used == CurlNamespace + "CurlPaste");
        AssertNone(
            cli.TypeUsages.Concat(app.TypeUsages)
                .Select(u => u.User)
                .Where(user => CurlParserTypes.Any(name => user.EndsWith("." + name, StringComparison.Ordinal))),
            "A front end defines its own curl parser; read curl's arguments with Inu.Core.Curl's");
    }

    private static bool IsUiAssembly(string assembly) =>
        UiAssemblyPrefixes.Any(prefix => assembly.StartsWith(prefix, StringComparison.Ordinal));

    private static bool IsFramework(string assembly) => AssemblyMetadata.FrameworkAssemblyNames.Contains(assembly);

    private static void AssertNone(IEnumerable<string> violations, string rule)
    {
        var found = violations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        Assert.True(found.Count == 0, $"{rule}:\n  " + string.Join("\n  ", found));
    }
}
