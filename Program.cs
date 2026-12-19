using System.Text.Json;

namespace GitKontrol;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

class Settings
{
    public string Root { get; set; } = "";

    static string FilePath => Path.Combine(AppContext.BaseDirectory, "GitKontrol.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }
}

partial class MainForm : Form
{
    readonly Settings settings = Settings.Load();
    string Root => settings.Root;
    readonly TabControl tabs = new() { Dock = DockStyle.Fill, Padding = new Point(14, 5) };
    readonly Font boldFont;

    static readonly Color Green = Color.FromArgb(22, 128, 61);
    static readonly Color Orange = Color.FromArgb(194, 98, 0);
    static readonly Color Red = Color.FromArgb(185, 28, 28);
    static readonly Color Gray = Color.FromArgb(100, 100, 100);

    public MainForm()
    {
        Text = "Git Kontrol";
        Font = new Font("Segoe UI", 9.75f);
        boldFont = new Font(Font, FontStyle.Bold);
        Size = new Size(1200, 780);
        MinimumSize = new Size(850, 550);
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        if (string.IsNullOrWhiteSpace(settings.Root) || !Directory.Exists(settings.Root))
            settings.Root = AppContext.BaseDirectory.TrimEnd('\\');

        tabs.TabPages.Add(BuildPullTab());
        tabs.TabPages.Add(BuildFileTab());
        Controls.Add(tabs);

        // Dosya/klasör sürükle-bırak: toplu commit kontrolü
        AllowDrop = true;
        DragEnter += (_, e) => { if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy; };
        DragDrop += async (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            {
                tabs.SelectedIndex = 1;
                await AnalyzeFilesAsync(paths.ToList(), allRepos: false);
            }
        };

        UpdateRootLabel();
        Shown += async (_, _) => await ScanAsync(fetch: false);
    }

    void SetBusy(bool busy)
    {
        foreach (var b in new Control[] { changeRootBtn, scanBtn, pullSelectedBtn, pullAllBtn, commitReposBtn, pushAllBtn, pickFilesBtn, pickFolderBtn, allPendingBtn, refreshFilesBtn, commitFilesBtn })
            b.Enabled = !busy;
        if (!busy) refreshFilesBtn.Enabled = lastInputs != null;
        UseWaitCursor = busy;
    }

    string RelName(string path)
    {
        var rel = Path.GetRelativePath(Root, path);
        return rel == "." ? Path.GetFileName(path) : rel.StartsWith("..") ? path : rel;
    }
}
