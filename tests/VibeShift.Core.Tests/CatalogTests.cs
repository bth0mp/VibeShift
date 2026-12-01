using VibeShift.Core.Catalog;
using VibeShift.Core.Processes;

namespace VibeShift.Core.Tests;

public class CatalogTests
{
    private const string Desk = @"C:\Program Files\WindowsApps\Claude_3.6556.2.0_x64__pzs8sxrjxfjjc\app\Claude.exe";
    private const string Cli = @"C:\Users\u\AppData\Roaming\Claude\claude-code\2.1.308\c17a819afb40\claude.exe";

    private static CatalogEntry? Match(string name, string? path, IReadOnlyList<CatalogEntry>? entries = null) =>
        AppCatalog.Match(new ProcInfo(42, 1, name, 10, 1), entries ?? AppCatalog.BuiltIn, _ => path, _ => null);

    [Fact]
    public void Claude_desktop_and_cli_are_told_apart_by_path()
    {
        Assert.Equal("claude-desktop", Match("claude", Desk)?.Id);
        Assert.Equal("cli-agents", Match("claude", Cli)?.Id);
        Assert.Null(Match("claude", path: null)); // unreadable path never matches a path rule
    }

    [Fact] // the Store app is Microsoft's Copilot; a copilot.exe anywhere else is GitHub's agent running in a terminal
    public void The_two_Copilots_are_told_apart_by_path()
    {
        Assert.Equal("copilot", Match("Copilot", @"C:\Program Files\WindowsApps\Microsoft.Copilot_1.25_x64__8wekyb3d8bbwe\Copilot.exe")?.Id);
        Assert.Equal("cli-agents", Match("copilot", @"C:\Users\u\AppData\Local\Microsoft\WinGet\Packages\GitHub.Copilot\copilot.exe")?.Id);
    }

    [Theory] // 2026-11-30: editors this audience runs that had no row
    [InlineData("devenv", "visualstudio")]
    [InlineData("Antigravity", "antigravity")]
    [InlineData("Kiro", "kiro")]
    [InlineData("Zed", "zed")]
    public void Editor_rows_match(string name, string id) => Assert.Equal(id, Match(name, @"C:\x\" + name + ".exe")?.Id);

    [Fact] // a row added in an update must not start closing an app its user never chose to have closed
    public void Rows_added_after_1_10_are_off_by_default() =>
        Assert.All(AppCatalog.BuiltIn.Where(e => e.Id is "visualstudio" or "antigravity" or "kiro" or "zed"), e => Assert.False(e.DefaultOn));

    [Fact]
    public void Names_match_case_insensitively() => Assert.Equal("cursor", Match("cursor", @"C:\x\Cursor.exe")?.Id);

    [Fact]
    public void Custom_entry_matches_only_its_exact_path()
    {
        var entries = new[] { AppCatalog.Custom(@"C:\Tools\Thing\thing.exe") };
        Assert.Equal(@"custom:c:\tools\thing\thing.exe", Match("thing", @"C:\Tools\Thing\thing.exe", entries)?.Id);
        Assert.Null(Match("thing", @"C:\Other\thing.exe", entries));
    }

    [Fact]
    public void Custom_entry_defaults()
    {
        var e = AppCatalog.Custom(@"C:\Tools\Thing\thing.exe");
        Assert.Equal(EntryKind.Custom, e.Kind);
        Assert.Equal("thing", e.Name); // no version info on a missing file -> file name
        Assert.True(e.DefaultOn);
        Assert.True(e.Reopen);
    }

    [Theory]
    [InlineData("node", "\"node\" \"C:\\npm-cache\\@wonderwhy-er\\desktop-commander\\dist\\index.js\"", true)]
    [InlineData("uvx", "uvx mcp-server-fetch", true)]
    [InlineData("cmd", "cmd /c npx -y @modelcontextprotocol/server-filesystem C:\\", true)]
    [InlineData("pythonw", "\"D:\\x\\.venv\\Scripts\\pythonw.exe\" -m coinwatch --data-dir C:\\cw run --host 127.0.0.1 --port 8000", false)]
    [InlineData("Code", "Code.exe --mcp", false)]
    [InlineData("node", null, false)]
    // review I2: "mcp" must be its own token, not part of a user or folder name
    [InlineData("node", "node C:\\Users\\McPherson\\app.js", false)]
    [InlineData("node", "node D:\\games\\mcpe\\server.js", false)]
    [InlineData("python", "python mcp_server.py", true)]
    [InlineData("node", "node C:\\x\\weather-mcp\\index.js", true)]
    // audit A4: the token in the interpreter's own path or the project folder isn't an MCP server
    [InlineData("python", "C:\\Users\\u\\miniconda3\\envs\\mcp\\python.exe -m ipykernel_launcher -f k.json", false)]
    [InlineData("python", "\"C:\\my tools\\envs\\mcp\\python.exe\" -m ipykernel_launcher", false)]
    [InlineData("node", "node C:\\dev\\my-mcp-app\\node_modules\\vite\\bin\\vite.js --port 5173", false)]
    [InlineData("node", "\"C:\\Program Files\\nodejs\\node.exe\" C:\\npm-cache\\_npx\\4b4c\\node_modules\\@modelcontextprotocol\\server-filesystem\\dist\\index.js C:\\", true)]
    [InlineData("node", "node C:\\npm-cache\\_npx\\4b4c\\node_modules\\.bin\\..\\@upstash\\context7-mcp\\dist\\index.js", true)]
    public void Mcp_matching(string name, string? cmd, bool expected) => Assert.Equal(expected, McpMatcher.IsMcp(name, cmd));

    [Fact] // M12: command lines cost a process handle; only runtimes need one
    public void Non_runtime_processes_never_have_their_command_line_read()
    {
        int calls = 0;
        AppCatalog.Match(new ProcInfo(42, 1, "notepad2", 10, 1), AppCatalog.BuiltIn, _ => null, _ => { calls++; return null; });
        Assert.Equal(0, calls);
    }

    [Fact] // M12: custom entries read file version info once, not every refresh
    public void Custom_entries_are_cached() => Assert.Same(AppCatalog.Custom(@"C:\T\x.exe"), AppCatalog.Custom(@"C:\T\x.exe"));

    [Theory] // M13: npm-installed agents run as node; they're CLI agents, not MCP servers
    [InlineData("node \"C:\\Users\\u\\AppData\\Roaming\\npm\\node_modules\\@anthropic-ai\\claude-code\\cli.js\" --mcp-config m.json")]
    [InlineData("node C:/npm/node_modules/@google/gemini-cli/dist/index.js")]
    [InlineData("node C:\\npm\\node_modules\\@openai\\codex\\bin\\codex.js")]
    [InlineData("node C:\\npm\\node_modules\\@github\\copilot\\index.js")]
    public void Npm_installed_agents_are_cli_agents(string cmd) =>
        Assert.Equal("cli-agents", AppCatalog.Match(new ProcInfo(42, 1, "node", 10, 1), AppCatalog.BuiltIn, _ => null, _ => cmd)?.Id);

    [Theory] // 1.1: browsers and desktop extras rows
    [InlineData("firefox", "browsers")]
    [InlineData("chrome", "browsers")]
    [InlineData("msedge", "browsers")]
    [InlineData("wallpaper64", "wallpaper-engine")]
    [InlineData("PowerToys", "powertoys")]
    [InlineData("Microsoft.CmdPal.UI", "powertoys")]
    [InlineData("Widgets", "widgets")]
    public void Extra_rows_match(string name, string id) => Assert.Equal(id, Match(name, @"C:\x\" + name + ".exe")?.Id);

    [Fact] // 1.1: every new row is opt-in
    public void Extra_rows_are_off_by_default() =>
        Assert.All(AppCatalog.BuiltIn.Where(e => e.Id is "browsers" or "wallpaper-engine" or "powertoys" or "widgets"), e => Assert.False(e.DefaultOn));

    [Fact] // 1.0.1 review #5: updating an agent with npm isn't running the agent
    public void Installing_an_agent_with_npm_is_not_the_agent() =>
        Assert.Null(AppCatalog.Match(new ProcInfo(42, 1, "node", 10, 1), AppCatalog.BuiltIn, _ => null,
            _ => "node C:\\nodejs\\node_modules\\npm\\bin\\npm-cli.js install -g @anthropic-ai/claude-code"));

    [Fact]
    public void Installing_Copilot_with_npm_is_not_the_agent() =>
        Assert.Null(AppCatalog.Match(new ProcInfo(42, 1, "node", 10, 1), AppCatalog.BuiltIn, _ => null,
            _ => "node C:\\nodejs\\node_modules\\npm\\bin\\npm-cli.js install -g @github/copilot"));

    [Fact] // nor is installing it from a downloaded copy whose path happens to hold the package's name
    public void Installing_Copilot_from_a_folder_is_not_the_agent() =>
        Assert.Null(AppCatalog.Match(new ProcInfo(42, 1, "node", 10, 1), AppCatalog.BuiltIn, _ => null,
            _ => "node C:\\nodejs\\node_modules\\npm\\bin\\npm-cli.js install -g C:\\dl\\@github\\copilot\\copilot-1.0.0.tgz"));

    [Fact]
    public void Mcp_entry_matches_through_command_line()
    {
        var p = new ProcInfo(42, 1, "node", 10, 1);
        Assert.Equal("mcp", AppCatalog.Match(p, AppCatalog.BuiltIn, _ => null, _ => "node mcp-server-x")?.Id);
        Assert.Null(AppCatalog.Match(p, AppCatalog.BuiltIn, _ => null, _ => "node server.js"));
    }

    [Fact]
    public void Block_list()
    {
        var none = new HashSet<int>();
        Assert.True(BlockList.IsBlocked("explorer", @"C:\Windows\explorer.exe", 5, 1, none));
        Assert.True(BlockList.IsBlocked("charmap", Environment.ExpandEnvironmentVariables(@"%WINDIR%\System32\charmap.exe"), 5, 1, none));
        Assert.True(BlockList.IsBlocked("VibeShift", null, 1, 1, none));
        Assert.True(BlockList.IsBlocked("deadlock", @"D:\Steam\steamapps\common\Deadlock\deadlock.exe", 7, 1, new HashSet<int> { 7 }));
        Assert.False(BlockList.IsBlocked("Cursor", @"C:\Program Files\cursor\Cursor.exe", 5, 1, none));
    }

    [Theory] // Settings lists a game by its file name, and by its folder too when that says more: every RPG Maker game is Game.exe
    [InlineData(@"D:\SteamLibrary\steamapps\common\Rusty's Retirement\Rusty's Retirement.exe", "Rusty's Retirement")]
    [InlineData(@"D:\Games\Omori\Game.exe", "Game (Omori)")]
    [InlineData(@"D:\game.exe", "game")]
    [InlineData("", "")]
    public void A_game_is_listed_by_its_name(string path, string expected) => Assert.Equal(expected, Format.FileLabel(path));

    // A file name can carry invisible characters that turn the letters after them around ("photo" + U+202E + "gpj.exe"
    // reads as photoexe.jpg). What is shown and asked about ("Was X a game?") has them taken out (2026-11-30
    // security review). Line breaks stay: a logged error has them, and a file name can't.
    [Fact]
    public void Invisible_marks_in_a_file_name_are_left_out_of_what_is_shown()
    {
        Assert.Equal("photogpj (Games)", Format.FileLabel("D:\\Games\\photo\u202Egpj.exe"));
        Assert.Equal("D:\\Games\\photogpj.exe", Format.Plain("D:\\Ga\u200Bmes\\pho\u200Fto\u202Egpj.exe\u0007"));
        Assert.Equal("at A\r\n\tat B", Format.Plain("at A\r\n\tat B"));
        Assert.Equal("ab", Format.Plain("a\u2028\u2029b")); // Unicode's own line and paragraph breaks
        Assert.Equal("ab", Format.Plain("a\U000E0041\U000E0020b")); // invisible "tag" letters: two halves each, past the basic plane
        Assert.Equal("a\U0001F600b", Format.Plain("a\U0001F600b")); // an emoji is two halves too, and stays
    }

    [Fact] // 177bba5 cut the whole path to 80 characters before taking the name from it: a long path lost its name
    public void A_long_path_still_gives_the_file_its_own_name()
    {
        const string path = @"D:\SteamLibrary\steamapps\common\A Game With A Very Long Folder Name Indeed\Binaries\Win64\Shipping\TheGame-Win64-Shipping.exe";
        Assert.True(path.Length > 80);
        Assert.Equal("TheGame-Win64-Shipping (Shipping)", Format.FileLabel(path));
        Assert.Equal(@"D:\Ga mes\", Format.FileLabel("D:\\Ga\r\nmes\\")); // no file name in it: the path, but still one line
        // ...and a name cut at 80 is not cut through the middle of a character (an emoji is two chars)
        Assert.Equal(new string('x', 79), Format.OneLine(new string('x', 79) + "\U0001F600"));
    }

    [Fact] // a name made of nothing but invisible characters cleans to nothing: a row with no label, "Playing ", and two
           // such apps that can't be told apart when one fails to reopen (2026-11-30 review). Each falls back to
           // something that can be read.
    public void A_name_with_nothing_visible_in_it_falls_back_to_something_readable()
    {
        Assert.Equal("Unnamed app", AppCatalog.Custom("C:\\T\\\u200B\u200B.exe").Name);
        Assert.Equal("A game", VibeShift.Core.Games.GameRules.DisplayName("D:\\Games\\\u200B.exe", []));
        Assert.Equal("Steam app 1422450", VibeShift.Core.Games.GameLibraries.ParseSteamAppManifest(
            "\"AppState\"\n{\n\"appid\" \"1422450\"\n\"name\" \"\u200B\"\n\"StateFlags\" \"4\"\n\"installdir\" \"Deadlock\"\n}")!.Name);
        Assert.Equal("Fortnite", VibeShift.Core.Games.GameLibraries.ParseEpicGame("{\"AppName\": \"Fortnite\", \"DisplayName\": \"\\u200B\"}")!.Name);
    }

    // What a screen reader is told after the Vibe page (or the tray's AI apps menu) opened or closed apps: what
    // happened, by what is true afterwards, not by what was asked for.
    [Theory]
    [InlineData(true, "Claude,Cursor", "", "Opened Claude and Cursor.")]
    [InlineData(true, "Claude", "Cursor", "Opened Claude. Couldn't open Cursor.")]
    [InlineData(true, "", "Cursor,Ollama", "Couldn't open Cursor and Ollama.")]
    [InlineData(false, "Claude,ChatGPT,Cursor", "", "Closed Claude, ChatGPT and Cursor.")]
    [InlineData(false, "Claude", "Cursor", "Closed Claude. Cursor is still open.")]
    [InlineData(false, "", "Cursor,Ollama", "Cursor and Ollama are still open.")]
    [InlineData(true, "", "", "")]
    public void Opening_or_closing_apps_is_summed_up_by_how_it_ended(bool open, string done, string notDone, string expected) =>
        Assert.Equal(expected, Format.AppsOutcome(open, done.Split(',', StringSplitOptions.RemoveEmptyEntries), notDone.Split(',', StringSplitOptions.RemoveEmptyEntries)));

    [Fact] // a name is one line, however it was written: an exe's product name can hold anything, line breaks included
    public void A_name_is_cleaned_to_one_line_where_it_is_made()
    {
        Assert.Equal("My Game Name", Format.OneLine("  My\r\nGame\t Name "));
        Assert.Equal(80, Format.OneLine(new string('x', 200)).Length);
        Assert.Equal("photo", AppCatalog.Custom("C:\\T\\pho\u202Eto.exe").Name);
        Assert.Equal("photogpj", VibeShift.Core.Games.GameRules.DisplayName("D:\\Games\\photo\u202Egpj.exe", []));
        Assert.Equal("Deadlock", VibeShift.Core.Games.GameLibraries.ParseSteamAppManifest(
            "\"AppState\"\n{\n\"appid\" \"1422450\"\n\"name\" \"Dead\u202Elock\"\n\"StateFlags\" \"4\"\n\"installdir\" \"Deadlock\"\n}")!.Name);
        Assert.Equal("Fortnite", VibeShift.Core.Games.GameLibraries.ParseEpicGame("{\"AppName\": \"Fortnite\", \"DisplayName\": \"Fort\\u202Enite\"}")!.Name);
    }

    [Theory] // which build wrote this log: a build of main between releases carries the last release's number
    [InlineData("1.10.1+07e86b4b6a8d6f06b8daeaa49968390bd03db1d3", "1.10.1+07e86b4")]
    [InlineData("1.10.1+abc", "1.10.1+abc")]
    [InlineData("1.10.1", "1.10.1")]
    [InlineData(null, "")]
    public void A_build_is_named_by_its_version_and_commit(string? informationalVersion, string expected) =>
        Assert.Equal(expected, Format.Build(informationalVersion));

    [Fact]
    public void Bytes_format()
    {
        Assert.Equal("640 MB", Format.Bytes(671_088_640));
        Assert.Equal("1.1 GB", Format.Bytes(1_181_116_006));
        Assert.Equal("0 MB", Format.Bytes(0));
    }
}
