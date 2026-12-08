namespace Inu.Cli.Tests;

/// <summary>
/// Decision 42's bookkeeping, on any platform, with a fake console. WindowsConsoleTests runs the
/// built inu on a real Windows console.
/// </summary>
public sealed class Utf8ConsoleOutputTests
{
    [Fact]
    public void A_console_on_code_page_437_is_switched_to_UTF_8_and_put_back_afterwards()
    {
        var console = new FakeConsole(437);

        using (var scope = Utf8ConsoleOutput.Begin(writesToConsole: true, console.Get, console.Set))
        {
            Assert.NotNull(scope);
            Assert.Equal(65001u, console.CodePage);
        }

        Assert.Equal(437u, console.CodePage);
        Assert.Equal([65001u, 437u], console.Sets);
    }

    [Fact]
    public void Output_that_is_not_a_console_leaves_the_code_page_alone()
    {
        var console = new FakeConsole(1252);

        var scope = Utf8ConsoleOutput.Begin(writesToConsole: false, console.Get, console.Set);

        Assert.Null(scope);
        Assert.Empty(console.Sets);
    }

    [Fact]
    public void A_console_already_on_UTF_8_is_not_touched()
    {
        var console = new FakeConsole(65001);

        Assert.Null(Utf8ConsoleOutput.Begin(writesToConsole: true, console.Get, console.Set));
        Assert.Empty(console.Sets);
    }

    [Fact]
    public void A_console_that_refuses_UTF_8_has_nothing_to_restore()
    {
        var console = new FakeConsole(437) { Refuses = true };

        Assert.Null(Utf8ConsoleOutput.Begin(writesToConsole: true, console.Get, console.Set));
        Assert.Equal(437u, console.CodePage);
    }

    [Fact]
    public void A_code_page_that_cannot_be_read_is_never_changed()
    {
        // GetConsoleOutputCP returns 0 when it fails; there would be nothing to put back.
        var console = new FakeConsole(0);

        Assert.Null(Utf8ConsoleOutput.Begin(writesToConsole: true, console.Get, console.Set));
        Assert.Empty(console.Sets);
    }

    [Fact]
    public void Restoring_early_on_a_second_Ctrl_C_and_again_on_exit_sets_the_original_once()
    {
        var console = new FakeConsole(1252);

        using (var scope = Utf8ConsoleOutput.Begin(writesToConsole: true, console.Get, console.Set)!)
        {
            Parallel.For(0, 8, _ => scope.Restore());
        }

        Assert.Equal([65001u, 1252u], console.Sets);
    }

    private sealed class FakeConsole(uint codePage)
    {
        public uint CodePage { get; private set; } = codePage;

        public bool Refuses { get; init; }

        public List<uint> Sets { get; } = [];

        public uint Get() => CodePage;

        public bool Set(uint value)
        {
            if (Refuses)
            {
                return false;
            }

            lock (Sets)
            {
                Sets.Add(value);
            }

            CodePage = value;
            return true;
        }
    }
}
