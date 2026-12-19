using System.Diagnostics;
using System.Text;

namespace GitKontrol;

partial class MainForm
{
    readonly Label rootLabel = new() { AutoSize = true, Padding = new Padding(0, 7, 8, 0) };
    readonly Button changeRootBtn = new() { Text = "Klasör değiştir…", AutoSize = true };
    readonly Button scanBtn = new() { Text = "Kontrol et (fetch)", AutoSize = true };
    readonly Button pullSelectedBtn = new() { Text = "Seçilenleri pull et", AutoSize = true };
    readonly Button pullAllBtn = new() { Text = "Eksik olanların hepsini pull et", AutoSize = true };
    readonly Button commitReposBtn = new() { Text = "Commit + push…", AutoSize = true };
    readonly Button pushAllBtn = new() { Text = "Push bekleyenlerin hepsini push et", AutoSize = true };
    readonly CheckBox onlyBehindChk = new() { Text = "Sadece işi bekleyenler", AutoSize = true, Padding = new Padding(8, 5, 0, 0) };
    readonly ContextMenuStrip repoMenu = new();
    readonly ListView repoList = new() { View = View.Details, CheckBoxes = true, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false };
    readonly ProgressBar progress = new() { Dock = DockStyle.Bottom, Height = 6, Style = ProgressBarStyle.Continuous };
    readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), BackColor = SystemColors.Window, WordWrap = false };
    readonly TextBox repoDetails = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), BackColor = SystemColors.Window, WordWrap = false, Text = "Ayrıntı görmek için listeden bir repo seçin." };
    readonly List<RepoInfo> repos = new();
    // Son pull hataları: repo yolu → (sorun, öneri, dosyalar, git çıktısı). Yeniden kontrolde kaybolmasın diye ayrı tutulur.
    readonly Dictionary<string, (string Problem, string Advice, List<string> Files, string Raw)> pullProblems = new(StringComparer.OrdinalIgnoreCase);

    TabPage BuildPullTab()
    {
        var page = new TabPage("Pull kontrolü") { Padding = new Padding(8) };

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 6) };
        top.Controls.AddRange(new Control[] { rootLabel, changeRootBtn, scanBtn, pullSelectedBtn, pullAllBtn, commitReposBtn, pushAllBtn, onlyBehindChk });
        new ToolTip().SetToolTip(commitReposBtn, "İşaretli repolar (ya da seçili satır) için commit penceresini açar");

        // Sağ tık menüsü
        RepoInfo? Sel() => repoList.SelectedItems.Count == 1 ? repoList.SelectedItems[0].Tag as RepoInfo : null;
        repoMenu.Items.Add("Commit + push…", null, async (_, _) => { if (Sel() is { } r) await CommitReposAsync(new() { r }); });
        repoMenu.Items.Add("Pull et", null, async (_, _) => { if (Sel() is { } r) await PullAsync(new() { r }); });
        repoMenu.Items.Add("Push et", null, async (_, _) => { if (Sel() is { } r) await PushAsync(new() { r }); });
        repoMenu.Items.Add(new ToolStripSeparator());
        repoMenu.Items.Add("VS Code'da aç", null, (_, _) => { if (Sel() is { } r) OpenInVsCode(r.Path); });
        repoMenu.Items.Add("Klasörü aç", null, (_, _) => { if (Sel() is { } r) Process.Start("explorer.exe", r.Path); });
        repoMenu.Items.Add("Terminalde aç", null, (_, _) => { if (Sel() is { } r) OpenTerminal(r.Path); });
        repoMenu.Opening += (_, e) =>
        {
            var r = Sel();
            if (r == null || !scanBtn.Enabled) { e.Cancel = true; return; }
            repoMenu.Items[0].Enabled = r.Dirty > 0 || r.Ahead > 0;
            repoMenu.Items[1].Enabled = r.Behind > 0;
            repoMenu.Items[2].Enabled = r.Ahead > 0 || (r.Upstream == "" && r.Branch is not ("" or "HEAD"));
        };
        repoList.ContextMenuStrip = repoMenu;

        repoList.Columns.Add("Repo", 300);
        repoList.Columns.Add("Dal", 95);
        repoList.Columns.Add("Geride", 60, HorizontalAlignment.Right);
        repoList.Columns.Add("İleride", 60, HorizontalAlignment.Right);
        repoList.Columns.Add("Yerel değişiklik", 105, HorizontalAlignment.Right);
        repoList.Columns.Add("Durum", 185);
        repoList.Columns.Add("Sorun", 360);
        repoList.DoubleClick += (_, _) =>
        {
            if (repoList.SelectedItems.Count == 1 && repoList.SelectedItems[0].Tag is RepoInfo r)
                Process.Start("explorer.exe", r.Path);
        };
        repoList.SelectedIndexChanged += (_, _) => ShowRepoDetails();

        var bottom = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        bottom.Panel1.Controls.Add(log);
        bottom.Panel2.Controls.Add(repoDetails);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(repoList);
        split.Panel2.Controls.Add(bottom);
        page.Controls.Add(split);
        page.Controls.Add(progress);
        page.Controls.Add(top);
        Shown += (_, _) =>
        {
            if (split.Height > 400) split.SplitterDistance = split.Height - 210;
            bottom.SplitterDistance = bottom.Width / 2;
        };

        changeRootBtn.Click += async (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = Root, Description = "Taranacak ana klasörü seçin" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            settings.Root = dlg.SelectedPath;
            settings.Save();
            UpdateRootLabel();
            await ScanAsync(fetch: false);
        };
        scanBtn.Click += async (_, _) => await ScanAsync(fetch: true);
        onlyBehindChk.CheckedChanged += (_, _) => RefreshList();
        pullSelectedBtn.Click += async (_, _) =>
        {
            var targets = repoList.CheckedItems.Cast<ListViewItem>().Select(i => (RepoInfo)i.Tag!).ToList();
            if (targets.Count == 0) { MessageBox.Show(this, "Önce listeden kutucuğu işaretleyerek repo seçin.", Text); return; }
            await PullAsync(targets);
        };
        pullAllBtn.Click += async (_, _) =>
        {
            var targets = repos.Where(r => r.NeedsPull).ToList();
            if (targets.Count == 0) { MessageBox.Show(this, "Pull gereken repo yok. (Güncel bilgi için önce 'Kontrol et (fetch)'e basın.)", Text); return; }
            var risky = targets.Where(r => r.RiskFiles.Count > 0).ToList();
            if (risky.Count > 0)
            {
                var msg = $"{risky.Count} repoda çakışma riski var (aynı dosyalar hem yerelde hem uzakta değişmiş):\n\n" +
                          string.Join("\n", risky.Take(10).Select(r => "• " + r.Name)) +
                          "\n\nGit bu repolarda değişikliklerinizi ezmez, pull'u durdurur. Diğerleri normal pull edilir.\nDevam edilsin mi?";
                if (MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            }
            await PullAsync(targets);
        };
        commitReposBtn.Click += async (_, _) =>
        {
            var targets = repoList.CheckedItems.Cast<ListViewItem>().Select(i => (RepoInfo)i.Tag!).ToList();
            if (targets.Count == 0 && repoList.SelectedItems.Count == 1) targets.Add((RepoInfo)repoList.SelectedItems[0].Tag!);
            if (targets.Count == 0) { MessageBox.Show(this, "Commit için listeden bir repo seçin ya da kutucuklarını işaretleyin.", Text); return; }
            await CommitReposAsync(targets);
        };
        pushAllBtn.Click += async (_, _) =>
        {
            var targets = repos.Where(r => r.State == RepoState.Ahead).ToList();
            var diverged = repos.Count(r => r.State == RepoState.Diverged);
            if (targets.Count == 0)
            {
                MessageBox.Show(this, "Push bekleyen repo yok." + (diverged > 0 ? $"\n({diverged} ayrışmış repo var; onlar önce pull ister.)" : ""), Text);
                return;
            }
            var msg = $"Şu {targets.Count} repodaki yerel commit'ler uzak repoya gönderilecek:\n\n" +
                      string.Join("\n", targets.Take(15).Select(r => $"• {r.Name}  ({r.Ahead} commit → {r.Upstream})")) +
                      (targets.Count > 15 ? $"\n… ve {targets.Count - 15} repo daha" : "") +
                      (diverged > 0 ? $"\n\n{diverged} ayrışmış repo atlandı (önce pull gerekiyor)." : "") +
                      "\n\nDevam edilsin mi?";
            if (MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await PushAsync(targets);
        };
        return page;
    }

    static void OpenInVsCode(string path)
    {
        try { Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "code", path }, CreateNoWindow = true, UseShellExecute = false }); }
        catch (Exception ex) { MessageBox.Show("VS Code açılamadı: " + ex.Message); }
    }

    static void OpenTerminal(string path)
    {
        try { Process.Start(new ProcessStartInfo("wt.exe") { ArgumentList = { "-d", path }, UseShellExecute = false }); }
        catch { Process.Start(new ProcessStartInfo("powershell.exe") { WorkingDirectory = path, UseShellExecute = true }); }
    }

    async Task CommitReposAsync(List<RepoInfo> targets)
    {
        var todo = targets.Where(r => r.Dirty > 0 || r.Ahead > 0 || r.State == RepoState.Conflict).ToList();
        foreach (var r in targets.Except(todo)) Log($"  – {r.Name}: commit ya da push edilecek bir şey yok, atlandı.");
        SetBusy(true);
        try
        {
            for (int i = 0; i < todo.Count; i++)
            {
                var r = todo[i];
                using var dlg = new CommitDialog(r.Path, r.Name, null, todo.Count > 1 ? $"{i + 1}/{todo.Count}" : null, todo.Count > 1);
                dlg.ShowDialog(this);
                if (dlg.LogLines.Count > 0) Log($"Commit/push: {r.Name}");
                foreach (var l in dlg.LogLines) Log(l);
                if (dlg.Committed || dlg.Pushed) pullProblems.Remove(r.Path);
                ReplaceRepo(await Task.Run(() => RepoInfo.CheckAsync(r.Path, r.Name, fetch: false)));
                if (dlg.CancelAll) break;
            }
            foreach (ListViewItem item in repoList.Items) item.Checked = false;
        }
        finally { SetBusy(false); }
    }

    async Task PushAsync(List<RepoInfo> targets)
    {
        SetBusy(true);
        try
        {
            progress.Maximum = targets.Count;
            progress.Value = 0;
            int ok = 0;
            foreach (var r in targets)
            {
                Log($"Push: {r.Name} …");
                var res = r.Upstream != ""
                    ? await Git.RunAsync(r.Path, 300_000, "push")
                    : await Git.RunAsync(r.Path, 300_000, "push", "-u", "origin", "HEAD");
                if (res.Ok)
                {
                    ok++;
                    pullProblems.Remove(r.Path);
                    Log($"  ✓ {r.Name}: push edildi ({r.Ahead} commit)");
                }
                else
                {
                    var raw = res.TimedOut ? "zaman aşımı (5 dk)" : (res.Err + "\n" + res.Out).Trim();
                    var (problem, advice) = Git.ClassifyPushError(raw);
                    pullProblems[r.Path] = ("Push: " + problem, advice, new List<string>(), raw);
                    Log($"  ✗ {r.Name}: {problem}");
                    if (advice != "") Log($"      Öneri: {advice}");
                }
                ReplaceRepo(await Task.Run(() => RepoInfo.CheckAsync(r.Path, r.Name, fetch: false)));
                progress.Value++;
            }
            Log($"Push bitti: {ok}/{targets.Count} başarılı.");
        }
        finally { SetBusy(false); }
    }

    void UpdateRootLabel() => rootLabel.Text = "Klasör: " + Root;

    void Log(string msg) => log.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg.Replace("\n", Environment.NewLine)}{Environment.NewLine}");

    async Task ScanAsync(bool fetch)
    {
        SetBusy(true);
        try
        {
            Log(fetch ? $"Uzak depolar sorgulanıyor (git fetch): {Root}" : $"Repolar taranıyor: {Root}");
            if (fetch) pullProblems.Clear();
            var paths = await Task.Run(() => Git.FindRepos(Root));
            repos.Clear();
            repos.AddRange(paths.Select(p => new RepoInfo { Path = p, Name = RelName(p) }));
            RefreshList();
            if (paths.Count == 0) { Log("Bu klasörde git reposu bulunamadı."); return; }

            progress.Maximum = paths.Count;
            progress.Value = 0;
            using var gate = new SemaphoreSlim(fetch ? 6 : 10);
            var tasks = repos.ToList().Select(async old =>
            {
                await gate.WaitAsync();
                try { return await Task.Run(() => RepoInfo.CheckAsync(old.Path, old.Name, fetch)); }
                finally { gate.Release(); }
            }).ToList();

            while (tasks.Count > 0)
            {
                var done = await Task.WhenAny(tasks);
                tasks.Remove(done);
                ReplaceRepo(await done);
                progress.Value++;
            }

            var parts = new List<string> { $"{repos.Count} repo kontrol edildi", $"pull gereken: {repos.Count(r => r.NeedsPull)}" };
            void Add(string label, int n) { if (n > 0) parts.Add($"{label}: {n}"); }
            Add("çakışma riski", repos.Count(r => r.RiskFiles.Count > 0));
            Add("ayrışmış", repos.Count(r => r.State == RepoState.Diverged));
            Add("çakışmalı/yarım işlem", repos.Count(r => r.State == RepoState.Conflict));
            Add("hatalı", repos.Count(r => r.State == RepoState.Error));
            Log(string.Join(", ", parts) + "." + (fetch ? "" : "  (Uzaktan güncel bilgi için 'Kontrol et (fetch)'.)"));
            foreach (var r in repos.Where(r => r.HasProblem)) Log($"  ! {r.Name}: {(r.State == RepoState.Error ? r.Error : r.ProblemText)}");
        }
        finally { SetBusy(false); }
    }

    void ReplaceRepo(RepoInfo info)
    {
        if (pullProblems.TryGetValue(info.Path, out var p))
        {
            info.PullProblem = p.Problem; info.PullAdvice = p.Advice; info.PullFiles = p.Files; info.PullRaw = p.Raw;
        }
        var i = repos.FindIndex(r => r.Path == info.Path);
        if (i >= 0) repos[i] = info; else repos.Add(info);
        RefreshList();
    }

    void RefreshList()
    {
        var checkedPaths = repoList.CheckedItems.Cast<ListViewItem>().Select(i => ((RepoInfo)i.Tag!).Path).ToHashSet();
        var selectedPath = repoList.SelectedItems.Count > 0 ? ((RepoInfo)repoList.SelectedItems[0].Tag!).Path : null;
        var topIndex = repoList.TopItem?.Index ?? 0;
        repoList.BeginUpdate();
        repoList.Items.Clear();
        foreach (var r in repos)
        {
            if (onlyBehindChk.Checked && !(r.NeedsPull || r.HasProblem || r.Dirty > 0 || r.Ahead > 0)) continue;
            var problem = r.State == RepoState.Error ? r.Error : r.ProblemText;
            var item = new ListViewItem(new[]
            {
                r.Name, r.Branch,
                r.Upstream == "" ? "" : r.Behind.ToString(),
                r.Upstream == "" ? "" : r.Ahead.ToString(),
                r.Dirty == 0 ? "" : $"{r.Dirty} dosya",
                r.StateText,
                problem,
            }) { Tag = r, Checked = checkedPaths.Contains(r.Path), UseItemStyleForSubItems = false };
            var color = r.State switch
            {
                RepoState.Behind => Orange,
                RepoState.Diverged or RepoState.Error or RepoState.Conflict => Red,
                RepoState.UpToDate => Green,
                RepoState.Unknown => Gray,
                _ => SystemColors.WindowText,
            };
            var bold = r.NeedsPull || r.HasProblem;
            foreach (ListViewItem.ListViewSubItem s in item.SubItems)
            {
                s.ForeColor = color;
                if (bold) s.Font = boldFont;
            }
            item.SubItems[6].ForeColor = Red;
            repoList.Items.Add(item);
            if (r.Path == selectedPath) item.Selected = true;
        }
        repoList.EndUpdate();
        if (repoList.Items.Count > 0) repoList.TopItem = repoList.Items[Math.Min(topIndex, repoList.Items.Count - 1)];
        ShowRepoDetails();
    }

    void ShowRepoDetails()
    {
        if (repoList.SelectedItems.Count == 0 || repoList.SelectedItems[0].Tag is not RepoInfo r) return;
        var sb = new StringBuilder();
        sb.AppendLine(r.Path);
        sb.AppendLine($"Dal: {r.Branch}" + (r.Upstream != "" ? $"  →  {r.Upstream}   (geride {r.Behind}, ileride {r.Ahead})" : "  (uzak dal yok)"));
        sb.AppendLine($"Durum: {r.StateText}");

        void Files(string title, IEnumerable<string> files)
        {
            var list = files.ToList();
            if (list.Count == 0) return;
            sb.AppendLine();
            sb.AppendLine($"{title} ({list.Count}):");
            foreach (var f in list.Take(40)) sb.AppendLine("   " + f);
            if (list.Count > 40) sb.AppendLine($"   … ve {list.Count - 40} dosya daha");
        }

        if (r.Operation != "")
        {
            sb.AppendLine();
            sb.AppendLine($"⚠ YARIM KALMIŞ {r.Operation.ToUpperInvariant()} VAR");
            sb.AppendLine($"   Öneri: çakışmaları çözüp 'git add' + 'git {(r.Operation == "rebase" ? "rebase --continue" : "commit")}' yapın");
            sb.AppendLine($"          ya da iptal edin: git {r.Operation} --abort");
        }
        Files("⚠ Çakışan dosyalar (merge edilmemiş)", r.ConflictFiles);
        if (r.PullProblem != "")
        {
            sb.AppendLine();
            sb.AppendLine("✗ Son işlem başarısız: " + r.PullProblem);
            if (r.PullAdvice != "") sb.AppendLine("   Öneri: " + r.PullAdvice);
            Files("   İlgili dosyalar", r.PullFiles);
        }
        if (r.RiskFiles.Count > 0)
        {
            Files("⚠ Çakışma riski: hem yerelde (commit edilmemiş) hem uzakta değişmiş", r.RiskFiles);
            sb.AppendLine("   Pull bu dosyalar yüzünden durabilir. Önce commit edin ya da stash'leyin.");
        }
        if (r.State == RepoState.Diverged)
        {
            sb.AppendLine();
            sb.AppendLine("⚠ Hem yerelde hem uzakta yeni commit var. Uygulama yalnızca güvenli (fast-forward) pull yapar;");
            sb.AppendLine("   bu repoyu 'git pull --rebase' ya da 'git pull' (merge) ile elle birleştirin.");
        }
        Files("Commit edilmemiş değişiklikler", r.Changes.Where(c => !Git.IsUnmerged(c.X, c.Y)).Select(c => $"{c.X}{c.Y} {c.Path}"));
        if (r.PullRaw != "")
        {
            sb.AppendLine();
            sb.AppendLine("--- git çıktısı ---");
            sb.AppendLine(r.PullRaw.Trim());
        }
        repoDetails.Text = sb.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
    }

    async Task PullAsync(List<RepoInfo> targets)
    {
        SetBusy(true);
        try
        {
            progress.Maximum = targets.Count;
            progress.Value = 0;
            int ok = 0;
            foreach (var r in targets)
            {
                Log($"Pull: {r.Name} …");
                // --ff-only: merge commit'i oluşturmaz; yerel değişikliği ezecekse ya da dallar ayrışmışsa durur
                var res = await Git.RunAsync(r.Path, 180_000, "pull", "--ff-only");
                if (res.Ok)
                {
                    ok++;
                    pullProblems.Remove(r.Path);
                    var summary = res.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                         .LastOrDefault(l => l.Contains("changed") || l.Contains("Already up to date")) ?? "tamam";
                    Log($"  ✓ {r.Name}: {summary}");
                }
                else
                {
                    var raw = (res.Err + "\n" + res.Out).Trim();
                    if (res.TimedOut) raw = "zaman aşımı (3 dk)";
                    var (problem, advice, files) = Git.ClassifyPullError(raw);
                    pullProblems[r.Path] = (problem, advice, files, raw);
                    Log($"  ✗ {r.Name}: {problem}" + (files.Count > 0 ? $"  [{string.Join(", ", files.Take(5))}{(files.Count > 5 ? ", …" : "")}]" : ""));
                    if (advice != "") Log($"      Öneri: {advice}");
                }
                ReplaceRepo(await Task.Run(() => RepoInfo.CheckAsync(r.Path, r.Name, fetch: false)));
                progress.Value++;
            }
            Log($"Pull bitti: {ok}/{targets.Count} başarılı." + (ok < targets.Count ? " Başarısız olanların sebebi 'Sorun' sütununda; ayrıntı için repoyu seçin." : ""));
            foreach (ListViewItem i in repoList.Items) i.Checked = false;
        }
        finally { SetBusy(false); }
    }
}
