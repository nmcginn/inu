using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core.Auth;
using Inu.Core.Settings;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// M11c (decision 132): the OAuth 2.0 profiles <c>inu send --oauth2-profile</c> uses are listed and
/// edited in a panel opened from Settings, kept in INU's database as typed when saved, and nothing
/// changes until Save, which refuses what <c>inu send</c> couldn't use.
/// </summary>
public sealed class OAuth2ProfilesTests
{
    private static void Fill(OAuth2ProfileRowViewModel row, string name, string tokenUrl, string clientId, string secret = "", string scope = "", bool basic = false)
    {
        row.Name = name;
        row.TokenUrl = tokenUrl;
        row.ClientId = clientId;
        row.ClientSecret = secret;
        row.Scope = scope;
        row.CredentialsInHeader = basic;
    }

    [AvaloniaFact]
    public async Task Profiles_saved_in_the_panel_are_kept_in_INU_s_database_and_read_back_by_the_next_window()
    {
        var services = Services();
        await using (var first = new MainWindowViewModel(services))
        {
            await first.StartAsync();
            first.OpenOAuth2ProfilesCommand.Execute(null);
            var panel = first.OAuth2Profiles!;
            // An empty panel starts with one profile to fill in.
            var row = Assert.Single(panel.Profiles);
            Fill(row, " staging ", " https://auth.example.test/oauth/token ", "shop", "s3cr3t 犬", "orders:read");
            panel.AddProfileCommand.Execute(null);
            Fill(panel.Profiles[1], "dev box", "http://[::1]:8080/token", "柴", basic: true);
            // A row left empty is left out, as an empty variable row is.
            panel.AddProfileCommand.Execute(null);

            panel.SaveCommand.Execute(null);
            await first.Settings.Saving;

            Assert.Null(first.OAuth2Profiles);
            Assert.Null(first.Settings.Error);
        }

        OAuth2Profile[] expected =
        [
            new() { Name = "staging", TokenUrl = "https://auth.example.test/oauth/token", ClientId = "shop", ClientSecret = "s3cr3t 犬", Scope = "orders:read" },
            new() { Name = "dev box", TokenUrl = "http://[::1]:8080/token", ClientId = "柴", CredentialsInHeader = true },
        ];
        // The CLI's read, which inu send --oauth2-profile makes.
        Assert.Equal(expected, (await services.Settings!.ReadAsync(Token)).Settings.OAuth2Profiles);

        await using var second = new MainWindowViewModel(services);
        await second.StartAsync();
        Assert.Equal(expected, second.Settings.OAuth2Profiles);
        second.OpenOAuth2ProfilesCommand.Execute(null);
        Assert.Equal(["staging", "dev box"], second.OAuth2Profiles!.Profiles.Select(p => p.Name));
        Assert.Equal(["inu send --oauth2-profile staging <url>", "inu send --oauth2-profile 'dev box' <url>"], second.OAuth2Profiles.Profiles.Select(p => p.Usage));

        // Removing one and saving keeps the rest.
        second.OAuth2Profiles.RemoveProfileCommand.Execute(second.OAuth2Profiles.Profiles[0]);
        second.OAuth2Profiles.SaveCommand.Execute(null);
        await second.Settings.Saving;
        Assert.Equal([expected[1]], (await services.Settings.ReadAsync(Token)).Settings.OAuth2Profiles);
    }

    [AvaloniaFact]
    public async Task Save_refuses_what_inu_send_couldn_t_use_and_Cancel_changes_nothing()
    {
        var services = Services();
        await using var vm = new MainWindowViewModel(services);
        await vm.StartAsync();
        vm.OpenOAuth2ProfilesCommand.Execute(null);
        var panel = vm.OAuth2Profiles!;
        Fill(panel.Profiles[0], "staging", "auth.example.test/token", "shop", "s3cr3t");

        panel.SaveCommand.Execute(null);

        Assert.Same(panel, vm.OAuth2Profiles);
        Assert.StartsWith("The profile 'staging''s token URL can't be used: ", panel.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t", panel.Error, StringComparison.Ordinal);
        Assert.Empty(vm.Settings.OAuth2Profiles);

        panel.Profiles[0].TokenUrl = "https://auth.example.test/token";
        panel.AddProfileCommand.Execute(null);
        Fill(panel.Profiles[1], "STAGING", "https://auth.example.test/token", "other");
        panel.SaveCommand.Execute(null);
        Assert.Equal("Two profiles are called 'STAGING' (ignoring case), so --oauth2-profile couldn't tell them apart. Rename one.", panel.Error);

        panel.CloseCommand.Execute(null);
        Assert.Null(vm.OAuth2Profiles);
        await vm.Settings.Saving;
        Assert.Empty(vm.Settings.OAuth2Profiles);
        Assert.Empty((await services.Settings!.LoadAsync(Token)).Settings.OAuth2Profiles);
    }

    [AvaloniaFact]
    public async Task The_panel_opens_from_Settings_over_the_window_hides_secrets_until_asked_and_takes_the_keyboard()
    {
        var services = Services();
        Assert.Null(await services.Settings!.SaveAsync(
            new AppSettings { OAuth2Profiles = [new() { Name = "staging", TokenUrl = "https://auth.example.test/token", ClientId = "shop", ClientSecret = "s3cr3t", Scope = "orders:read" }] },
            Token));
        await using var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.StartAsync();

        var settings = window.Named<Button>("SettingsButton");
        var flyout = (Flyout)settings.Flyout!;
        flyout.ShowAt(settings);
        var flyoutPanel = (Panel)flyout.Content!;
        await WaitUntilAsync(() => flyoutPanel.IsVisible && flyoutPanel.IsArrangeValid, because: "the flyout to open");
        var open = flyoutPanel.Named<Button>("OAuth2ProfilesButton");
        ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(open)).Invoke();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(vm.OAuth2Profiles);
        Assert.False(flyout.IsOpen);
        Assert.True(window.Named<Panel>("OAuth2ProfilesOverlay").IsVisible);
        var secret = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.PasswordChar == '●' && t.IsEffectivelyVisible);
        Assert.Equal("s3cr3t", secret.Text);
        Assert.False(secret.RevealPassword);
        using (var frame = window.CaptureRenderedFrame())
        {
            Frames.Keep(frame, "oauth2-profiles-panel");
        }

        vm.OAuth2Profiles!.ShowSecrets = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(secret.RevealPassword);

        // Ctrl+Enter is the panel's while it's open: the tab under it doesn't send.
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.False(vm.SelectedTab!.IsSending);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(vm.OAuth2Profiles);
        window.Close();
    }
}
