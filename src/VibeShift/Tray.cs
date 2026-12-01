using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using VibeShift.Core.Games;

namespace VibeShift;

/// <summary>
/// The icon by the clock (or under the ^ arrow). A small dot shows the mode at a glance: green for vibe coding,
/// purple for gaming. Left-click opens the window; right-click switches or quits.
/// </summary>
public sealed class Tray : IDisposable
{
    private readonly NotifyIcon icon;
    private readonly ToolStripMenuItem toggleItem;
    private readonly Icon codingIcon, gamingIcon;

    /// <param name="aiApps">The Vibe page's apps and whether each is running, checked when the menu opens.</param>
    /// <param name="setApp">Opens (true) or closes (false) one app by id.</param>
    public Tray(
        Action open,
        Func<Task> toggle,
        Action quit,
        Func<Task> openAll,
        Func<Task> closeAll,
        Func<IReadOnlyList<(string Id, string Name, bool Running)>> aiApps,
        Func<string, bool, Task> setApp,
        Func<string?> playText,
        Func<Task> play,
        Func<IReadOnlyList<(string Id, string Name)>> otherGames,
        Func<string, Task> playGame,
        Func<MainViewModel.GameStart> gameStart,
        Action<MainViewModel.GameStart> setGameStart,
        Func<string?> pauseText,
        Action togglePause)
    {
        var menu = new ContextMenuStrip();
        var playItem = new ToolStripMenuItem("Play", null, async (_, _) => await play()) { Font = new Font(menu.Font, FontStyle.Bold) };
        menu.Items.Add(playItem);
        // The next few games after that one, most recently played first: gaming mode, then the game picked.
        var othersItem = new ToolStripMenuItem("Play another game");
        othersItem.DropDownItems.Add(new ToolStripMenuItem("(looking...)") { Enabled = false }); // an item with no children has no arrow
        othersItem.DropDownOpening += (_, _) =>
        {
            othersItem.DropDownItems.Clear();
            foreach (var (id, name) in otherGames())
                othersItem.DropDownItems.Add(new ToolStripMenuItem(name.Replace("&", "&&"), null, async (_, _) => await playGame(id)));
        };
        menu.Items.Add(othersItem);
        menu.Opening += (_, _) =>
        {
            // "Play Deadlock": the Play button's game, shown only in vibe coding mode with a game to play.
            var text = playText();
            playItem.Text = text?.Replace("&", "&&") ?? ""; // a lone & would underline the next letter
            playItem.Visible = text is not null;
            othersItem.Visible = text is not null && otherGames().Count > 0;
        };
        toggleItem = new ToolStripMenuItem("Start gaming", null, async (_, _) => await toggle());
        menu.Items.Add(toggleItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open all AI apps", null, async (_, _) => await openAll());
        menu.Items.Add("Close all AI apps", null, async (_, _) => await closeAll());
        var appsItem = new ToolStripMenuItem("AI apps");
        appsItem.DropDownItems.Add(new ToolStripMenuItem("(checking...)") { Enabled = false });
        appsItem.DropDownOpening += (_, _) =>
        {
            // ✓ = running; click to open or close it, without opening the window.
            appsItem.DropDownItems.Clear();
            var apps = aiApps();
            foreach (var (id, name, running) in apps)
                appsItem.DropDownItems.Add(new ToolStripMenuItem(name, null, async (_, _) => await setApp(id, !running)) { Checked = running });
            if (apps.Count == 0) appsItem.DropDownItems.Add(new ToolStripMenuItem("No AI apps yet") { Enabled = false });
        };
        menu.Items.Add(appsItem);
        menu.Items.Add(new ToolStripSeparator());
        // The Settings page's "When a game starts", without opening the window: handy to pause Auto mode for an evening.
        var startItem = new ToolStripMenuItem("When a game starts");
        foreach (var (choice, label) in new[]
                 {
                     // the same three words as the Settings page
                     (MainViewModel.GameStart.Off, "Off"), (MainViewModel.GameStart.Ask, "Ask me"),
                     (MainViewModel.GameStart.Auto, "Automatic"),
                 })
            startItem.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, _) => setGameStart(choice)) { Tag = choice });
        // "Pause for 1 hour" / "Resume now (paused until 22:15)": for an evening when the apps should stay open
        // whatever starts, without having to remember to switch Auto mode back on. Not there when the choice is Off.
        var pauseSeparator = new ToolStripSeparator();
        var pauseItem = new ToolStripMenuItem("Pause for 1 hour", null, (_, _) => togglePause());
        startItem.DropDownItems.Add(pauseSeparator);
        startItem.DropDownItems.Add(pauseItem);
        startItem.DropDownOpening += (_, _) =>
        {
            foreach (var item in startItem.DropDownItems.OfType<ToolStripMenuItem>().Where(i => i.Tag is MainViewModel.GameStart))
                item.Checked = Equals(item.Tag, gameStart());
            var text = pauseText();
            pauseItem.Text = text ?? "";
            pauseItem.Visible = pauseSeparator.Visible = text is not null;
        };
        menu.Items.Add(startItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open VibeShift", null, (_, _) => open());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => quit());

        using (var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/VibeShift.ico")).Stream)
        using (var app = new Icon(stream, SystemInformation.SmallIconSize))
        {
            codingIcon = WithDot(app, Color.FromArgb(0x34, 0xd3, 0x99));
            gamingIcon = WithDot(app, Color.FromArgb(0xa8, 0x55, 0xf7));
        }
        icon = new NotifyIcon
        {
            Icon = codingIcon,
            ContextMenuStrip = menu,
            Text = "VibeShift: Vibe coding mode",
            Visible = true,
        };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) open();
        };
        // A click doesn't say which notification it was: only the newest has an action, and (unless it asked to keep
        // it) only while it's fresh. Later clicks (from the notification centre, on any older one) just open VibeShift.
        icon.BalloonTipClicked += (_, _) => ((Environment.TickCount64 <= balloonClickUntil ? balloonClick : null) ?? open)();
    }

    /// <summary>
    /// VIBESHIFT_QUIET set (to anything): notifications go to the log instead of the screen. For
    /// tools/live/quiet-check.ps1, whose test copy must show nothing at all while a game is running.
    /// </summary>
    private static readonly bool Quiet = Environment.GetEnvironmentVariable("VIBESHIFT_QUIET") is { Length: > 0 };

    private Action? balloonClick;
    private long balloonClickUntil; // uptime (Environment.TickCount64), so a changed clock neither ends nor extends it

    /// <param name="detail">A second tooltip line while gaming: "Playing Deadlock · freed 2.4 GB".</param>
    public void Update(Mode mode, string detail = "")
    {
        bool gaming = mode == Mode.Gaming;
        icon.Icon = gaming ? gamingIcon : codingIcon;
        string text = (gaming ? "VibeShift: Gaming mode" : "VibeShift: Vibe coding mode") + (gaming && detail.Length > 0 ? "\n" + detail : "");
        icon.Text = text.Length <= 127 ? text : text[..126] + "\u2026"; // the tooltip's hard limit
        toggleItem.Text = gaming ? "Back to vibe coding" : "Start gaming";
    }

    /// <summary>
    /// A Windows notification, e.g. "Back to vibe coding: opened Claude, ChatGPT". A click opens VibeShift, or runs
    /// <paramref name="onClick"/> (Auto mode's "keep my apps open"). Windows holds these back while a game runs full screen.
    /// </summary>
    /// <param name="clickExpires">
    /// False keeps <paramref name="onClick"/> until the next notification replaces it: for a question that is still
    /// worth answering from the notification centre, where a full-screen game sends it. The action then has to check
    /// for itself that it still applies.
    /// </param>
    public void Notify(string title, string text, Action? onClick = null, bool clickExpires = true)
    {
        if (Quiet)
        {
            VibeShift.Core.State.Log.Write($"Notification not shown (VIBESHIFT_QUIET): {title}: {text}");
            return;
        }
        balloonClick = onClick;
        balloonClickUntil = clickExpires ? Environment.TickCount64 + 30_000 : long.MaxValue;
        icon.ShowBalloonTip(5000, title, text, ToolTipIcon.None);
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
        codingIcon.Dispose();
        gamingIcon.Dispose();
    }

    /// <summary>The app icon with a mode-coloured dot (white-ringed so it shows on any taskbar) in the corner.</summary>
    private static Icon WithDot(Icon app, Color dot)
    {
        var size = SystemInformation.SmallIconSize;
        using var bmp = new Bitmap(size.Width, size.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.DrawIcon(app, new Rectangle(Point.Empty, size));
            int d = Math.Max(6, size.Width / 2);
            var ring = new Rectangle(size.Width - d, size.Height - d, d - 1, d - 1);
            using (var white = new SolidBrush(Color.White)) g.FillEllipse(white, ring);
            ring.Inflate(-Math.Max(1, d / 6), -Math.Max(1, d / 6));
            using (var fill = new SolidBrush(dot)) g.FillEllipse(fill, ring);
        }
        IntPtr handle = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone(); // the clone owns its own handle
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
