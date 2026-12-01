using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Navigation;
using Microsoft.Win32;
using VibeShift.Core.State;

namespace VibeShift;

public partial class MainWindow : Window
{
    private readonly MainViewModel vm;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        this.vm = vm;
        DataContext = vm;
        SourceInitialized += (_, _) => ThemeManager.ApplyChrome(this);
        // At 200% on a 1080p screen the work area is ~516 DIP: fit it (the lists scroll) rather than run off-screen.
        MaxHeight = SystemParameters.WorkArea.Height;
    }

    public void ShowPage(string page) =>
        (page switch { "vibe" => VibeTab, "apps" => AppsTab, "settings" => SettingsTab, _ => HomeTab }).IsChecked = true;

    // A screen reader says a live region's text only when it is told the text has changed. Nothing is made for it
    // unless one is listening, and a window that isn't on screen has nothing to say it with.
    private void Announce(object? sender, DataTransferEventArgs e)
    {
        if (!IsVisible || sender is not TextBlock { Text.Length: > 0 } region || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
        try { UIElementAutomationPeer.CreatePeerForElement(region)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged); }
        catch (Exception ex) { Log.Write("Screen reader announcement failed: " + ex.Message); } // never worth failing a switch for
    }

    private void AddVibeApp_Click(object sender, RoutedEventArgs e)
    {
        if (PickExe("Add an app to your Vibe page") is not { } path) return;
        vm.AddApp(path);
        if (vm.HasAppsMessage) AppsTab.IsChecked = true; // the reason it wasn't added is shown there
    }

    private void AddApp_Click(object sender, RoutedEventArgs e)
    {
        AppsTab.IsChecked = true;
        if (PickExe("Add an app for Gaming mode to close") is { } path) vm.AddApp(path);
    }

    private void AddSuggestion_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is SuggestionRow row) vm.AddApp(row.Path);
    }

    private void RemoveApp_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is AppRow row) vm.RemoveApp(row);
    }

    private void AddGame_Click(object sender, RoutedEventArgs e)
    {
        if (PickExe("Add a game for Auto mode") is { } path) vm.AddGame(path);
    }

    private void RemoveGame_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is string path) vm.RemoveGame(path);
    }

    private void RemoveNotGame_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is string path) vm.RemoveNotGame(path);
    }

    private void OpenLogFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(VibeShift.Core.Switching.ReopenTarget.Explorer, $"\"{vm.DataFolder}\"") { UseShellExecute = false })?.Dispose();

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        bool ok = true;
        try
        {
            System.Windows.Clipboard.SetText(vm.BugReportText());
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            ok = false; // another program has the clipboard open
        }
        vm.ReportCopied(ok);
    }

    private void WhatsNew_Click(object sender, RoutedEventArgs e)
    {
        if (vm.WhatsNewUrl is not { } url) return;
        vm.DismissWhatsNew(); // first: asked for once, even if no browser opens
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    }

    private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        e.Handled = true;
    }

    private string? PickExe(string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = "Programs (*.exe)|*.exe" };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
