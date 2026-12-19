namespace GitKontrol;

class FileRow
{
    public string Full = "", RepoRoot = "", RepoName = "", Rel = "", Status = "", Remote = "";
    public Color Color, RemoteColor = SystemColors.WindowText;
    public bool Uncommitted, Unpushed, RemoteChanged, Untracked, IsDir, Ignored, Conflict;
    public bool Pending => Uncommitted || Unpushed || RemoteChanged;
}

partial class MainForm
{
    readonly Button pickFilesBtn = new() { Text = "Dosya(lar) seç…", AutoSize = true };
    readonly Button pickFolderBtn = new() { Text = "Klasör seç…", AutoSize = true };
    readonly Button allPendingBtn = new() { Text = "Tüm repolarda commit/push bekleyenler", AutoSize = true };
    readonly Button refreshFilesBtn = new() { Text = "Yenile", AutoSize = true, Enabled = false };
    readonly Button commitFilesBtn = new() { Text = "Seçilenleri commit + push…", AutoSize = true };
    readonly CheckBox onlyPendingChk = new() { Text = "Sadece commit/push/pull bekleyenler", AutoSize = true, Padding = new Padding(8, 5, 0, 0) };
    readonly Label fileSummary = new() { AutoSize = true, Padding = new Padding(0, 4, 0, 4), Text = "Dosya ya da klasör seçin (birden fazla seçebilir, pencereye sürükleyip bırakabilirsiniz)." };
    readonly ListView fileList = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false };
    readonly Label fileHeadline = new() { Dock = DockStyle.Top, Height = 34, Font = new Font("Segoe UI Semibold", 12f), TextAlign = ContentAlignment.MiddleLeft };
    readonly TextBox fileDetails = new() { Dock = DockStyle.Top, Height = 92, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = SystemColors.Control };
    readonly ListView commitList = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill };
    readonly List<FileRow> fileRows = new();
    List<string>? lastInputs;
    bool lastAllRepos;
    int detailsVersion;
    const int MaxRows = 5000;

    TabPage BuildFileTab()
    {
        var page = new TabPage("Dosya commit durumu") { Padding = new Padding(8) };

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        top.Controls.AddRange(new Control[] { pickFilesBtn, pickFolderBtn, allPendingBtn, refreshFilesBtn, commitFilesBtn, onlyPendingChk });
        new ToolTip().SetToolTip(commitFilesBtn, "Listeden Ctrl/Shift ile birden çok dosya seçin; her repo için commit penceresi açılır");
        commitFilesBtn.Click += async (_, _) => await CommitSelectedFilesAsync();
        var summaryPanel = new Panel { Dock = DockStyle.Top, Height = 28 };
        fileSummary.Dock = DockStyle.Fill;
        summaryPanel.Controls.Add(fileSummary);

        fileList.Columns.Add("Dosya", 380);
        fileList.Columns.Add("Repo", 230);
        fileList.Columns.Add("Commit durumu", 290);
        fileList.Columns.Add("Push / Pull", 250);
        fileList.SelectedIndexChanged += async (_, _) =>
        {
            if (fileList.SelectedItems.Count == 1 && fileList.SelectedItems[0].Tag is FileRow r) await ShowFileDetailsAsync(r);
        };
        fileList.DoubleClick += (_, _) =>
        {
            if (fileList.SelectedItems.Count == 1 && fileList.SelectedItems[0].Tag is FileRow r && r.Full != "")
            {
                if (File.Exists(r.Full)) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{r.Full}\"");
                else if (Directory.Exists(r.Full)) System.Diagnostics.Process.Start("explorer.exe", r.Full);
            }
        };

        commitList.Columns.Add("Commit", 80);
        commitList.Columns.Add("Tarih", 130);
        commitList.Columns.Add("Yazar", 130);
        commitList.Columns.Add("Push", 110);
        commitList.Columns.Add("Mesaj", 560);
        var commitsLabel = new Label { Dock = DockStyle.Top, Height = 22, Text = "Seçili dosyaya dokunan yerel commit'ler:", TextAlign = ContentAlignment.BottomLeft };

        var detailPanel = new Panel { Dock = DockStyle.Fill };
        detailPanel.Controls.Add(commitList);
        detailPanel.Controls.Add(commitsLabel);
        detailPanel.Controls.Add(fileDetails);
        detailPanel.Controls.Add(fileHeadline);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        split.Panel1.Controls.Add(fileList);
        split.Panel2.Controls.Add(detailPanel);
        page.Controls.Add(split);
        page.Controls.Add(summaryPanel);
        page.Controls.Add(top);
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (tabs.SelectedTab == page && split.Tag == null && split.Height > 300) { split.SplitterDistance = split.Height / 2; split.Tag = 1; }
        };

        pickFilesBtn.Click += async (_, _) =>
        {
            using var dlg = new OpenFileDialog { Title = "Kontrol edilecek dosyaları seçin (birden fazla seçebilirsiniz)", Multiselect = true, InitialDirectory = Root };
            if (dlg.ShowDialog(this) == DialogResult.OK) await AnalyzeFilesAsync(dlg.FileNames.ToList(), allRepos: false);
        };
        pickFolderBtn.Click += async (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = Root, Description = "Klasör seçin: içindeki tüm dosyaların commit durumu listelenir", Multiselect = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) await AnalyzeFilesAsync(dlg.SelectedPaths.ToList(), allRepos: false);
        };
        allPendingBtn.Click += async (_, _) => await AnalyzeFilesAsync(new List<string>(), allRepos: true);
        refreshFilesBtn.Click += async (_, _) => { if (lastInputs != null) await AnalyzeFilesAsync(lastInputs, lastAllRepos); };
        onlyPendingChk.CheckedChanged += (_, _) => RefreshFileList();
        return page;
    }

    async Task AnalyzeFilesAsync(List<string> inputs, bool allRepos)
    {
        lastInputs = inputs;
        lastAllRepos = allRepos;
        SetBusy(true);
        try
        {
            fileSummary.Text = allRepos ? $"Tüm repolar taranıyor: {Root} …" : "Kontrol ediliyor…";
            fileList.Items.Clear();
            ClearFileDetails();
            var root = Root;
            var rows = await Task.Run(() => BuildRowsAsync(inputs, allRepos, root));
            fileRows.Clear();
            fileRows.AddRange(rows.OrderBy(r => r.RepoName, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Rel, StringComparer.OrdinalIgnoreCase));
            RefreshFileList();
        }
        finally { SetBusy(false); }
    }

    async Task<List<FileRow>> BuildRowsAsync(List<string> inputs, bool allRepos, string root)
    {
        var rows = new List<FileRow>();
        var groups = new Dictionary<string, List<(string Sel, bool IsDir)>>(StringComparer.OrdinalIgnoreCase);
        if (allRepos)
        {
            foreach (var repo in Git.FindRepos(root)) groups[repo] = new() { ("", true) };
        }
        else
        {
            foreach (var input in inputs)
            {
                var isDir = Directory.Exists(input);
                var dir = isDir ? input : Path.GetDirectoryName(input) ?? "";
                if (!Directory.Exists(dir))
                {
                    rows.Add(new FileRow { Full = input, Rel = Path.GetFileName(input), Status = "Bulunamadı", Color = Red });
                    continue;
                }
                var res = await Git.RunAsync(dir, "rev-parse", "--show-toplevel", "--show-prefix");
                if (!res.Ok)
                {
                    rows.Add(new FileRow { Full = input, Rel = input, RepoName = "(repo dışında)", Status = "Git reposu içinde değil", Color = Gray });
                    continue;
                }
                var lines = res.Out.Replace("\r", "").Split('\n');
                var top = lines[0].Trim().Replace('/', '\\');
                var prefix = lines.Length > 1 ? lines[1].Trim() : "";
                var sel = isDir ? prefix.TrimEnd('/') : prefix + Path.GetFileName(input);
                if (!groups.TryGetValue(top, out var list)) groups[top] = list = new();
                list.Add((sel, isDir));
            }
        }

        using var gate = new SemaphoreSlim(8);
        var tasks = groups.Select(async g =>
        {
            await gate.WaitAsync();
            try { return await RepoFileRowsAsync(g.Key, g.Value, includeClean: !allRepos); }
            finally { gate.Release(); }
        });
        foreach (var part in await Task.WhenAll(tasks)) rows.AddRange(part);
        return rows;
    }

    async Task<List<FileRow>> RepoFileRowsAsync(string repoRoot, List<(string Sel, bool IsDir)> sels, bool includeClean)
    {
        var cmp = StringComparer.OrdinalIgnoreCase;
        var rows = new List<FileRow>();
        var repoName = RelName(repoRoot);

        var st = await Git.RunAsync(repoRoot, 60_000, "status", "--porcelain=v1", "-z");
        if (!st.Ok)
        {
            rows.Add(new FileRow { Full = repoRoot, RepoRoot = "", RepoName = repoName, Rel = "", Status = "Hata: " + RepoInfo.FirstLine(st.Message), Color = Red });
            return rows;
        }
        var statusMap = new Dictionary<string, StatusEntry>(cmp);
        foreach (var e in Git.ParseStatusZ(st.Out)) statusMap.TryAdd(e.Path, e);

        var tracked = includeClean ? Git.Split0((await Git.RunAsync(repoRoot, 60_000, "ls-files", "-z")).Out) : new List<string>();
        var hasUp = (await Git.RunAsync(repoRoot, "rev-parse", "--abbrev-ref", "@{u}")).Ok;
        var unpushed = new HashSet<string>(cmp);
        var remoteChanged = new HashSet<string>(cmp);
        if (hasUp)
        {
            unpushed.UnionWith(Git.Split0((await Git.RunAsync(repoRoot, "diff", "--name-only", "-z", "@{u}...HEAD")).Out));
            remoteChanged.UnionWith(Git.Split0((await Git.RunAsync(repoRoot, "diff", "--name-only", "-z", "HEAD...@{u}")).Out));
        }

        var candidates = new HashSet<string>(cmp);
        candidates.UnionWith(statusMap.Keys);
        candidates.UnionWith(tracked);
        if (!includeClean) candidates.UnionWith(unpushed);

        bool Matches(string rel, (string Sel, bool IsDir) s)
        {
            var dirEntry = rel.EndsWith('/');
            if (s.IsDir)
                return s.Sel == "" || rel.Equals(s.Sel, StringComparison.OrdinalIgnoreCase)
                    || rel.StartsWith(s.Sel + "/", StringComparison.OrdinalIgnoreCase)
                    || (dirEntry && (s.Sel + "/").StartsWith(rel, StringComparison.OrdinalIgnoreCase));
            return rel.Equals(s.Sel, StringComparison.OrdinalIgnoreCase)
                || (dirEntry && s.Sel.StartsWith(rel, StringComparison.OrdinalIgnoreCase));
        }

        var matchedSels = new HashSet<string>(cmp);
        foreach (var rel in candidates)
        {
            var hit = sels.Where(s => Matches(rel, s)).ToList();
            if (hit.Count == 0) continue;
            foreach (var h in hit) matchedSels.Add(h.Sel);

            statusMap.TryGetValue(rel, out var e);
            var row = new FileRow
            {
                Full = Path.Combine(repoRoot, rel.TrimEnd('/').Replace('/', '\\')),
                RepoRoot = repoRoot, RepoName = repoName, Rel = rel,
                IsDir = rel.EndsWith('/'),
                Unpushed = unpushed.Contains(rel),
                RemoteChanged = remoteChanged.Contains(rel),
            };
            if (e is null) { row.Status = "Commit'li ✓"; row.Color = Green; }
            else
            {
                (row.Status, row.Color, row.Uncommitted) = Describe(e.X, e.Y, row.IsDir);
                row.Untracked = e.X == '?';
                row.Conflict = Git.IsUnmerged(e.X, e.Y);
            }
            if (!hasUp) { row.Remote = "Uzak dal yok"; row.RemoteColor = Gray; }
            else if (row.Untracked) { row.Remote = "—"; row.RemoteColor = Gray; }
            else
            {
                var parts = new List<string>();
                if (row.Unpushed) parts.Add("Push edilmedi");
                if (row.RemoteChanged) parts.Add(row.Uncommitted ? "uzakta da değişmiş ⚠ çakışma riski" : "uzakta yeni değişiklik (pull)");
                row.Remote = parts.Count == 0 ? "Güncel" : string.Join(" + ", parts);
                row.RemoteColor = row.RemoteChanged && row.Uncommitted ? Red : parts.Count > 0 ? Orange : Green;
                if (parts.Count > 0) row.Remote = char.ToUpper(row.Remote[0]) + row.Remote[1..];
            }
            rows.Add(row);
        }

        // Seçilen ama listede hiç çıkmayan dosya: ne takipte ne değişiklikte → .gitignore ile yok sayılıyor
        foreach (var s in sels.Where(s => !s.IsDir && !matchedSels.Contains(s.Sel)))
        {
            rows.Add(new FileRow
            {
                Full = Path.Combine(repoRoot, s.Sel.Replace('/', '\\')), RepoRoot = repoRoot, RepoName = repoName, Rel = s.Sel,
                Status = "Git yok sayıyor (.gitignore), commit edilmez", Color = Gray, Ignored = true, Remote = "—", RemoteColor = Gray,
            });
        }
        return rows;
    }

    async Task CommitSelectedFilesAsync()
    {
        var rows = fileList.SelectedItems.Cast<ListViewItem>().Select(i => (FileRow)i.Tag!).ToList();
        if (rows.Count == 0) rows = fileRows.Where(r => r.Uncommitted || r.Unpushed).ToList();
        var groups = rows.Where(r => r.RepoRoot != "" && (r.Uncommitted || r.Unpushed))
                         .GroupBy(r => r.RepoRoot, StringComparer.OrdinalIgnoreCase).ToList();
        if (groups.Count == 0)
        {
            MessageBox.Show(this, "Seçili dosyalar arasında commit ya da push bekleyen yok.\n(Listeden Ctrl/Shift ile dosya seçin; hiç seçmezseniz listedeki bekleyenlerin hepsi alınır.)", Text);
            return;
        }
        SetBusy(true);
        try
        {
            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                var pre = new HashSet<string>(g.Where(r => r.Uncommitted).Select(r => r.Rel), StringComparer.OrdinalIgnoreCase);
                var name = g.First().RepoName;
                using var dlg = new CommitDialog(g.Key, name, pre, groups.Count > 1 ? $"{i + 1}/{groups.Count}" : null, groups.Count > 1);
                dlg.ShowDialog(this);
                if (dlg.LogLines.Count > 0) Log($"Commit/push: {name}");
                foreach (var l in dlg.LogLines) Log(l);
                if (dlg.CancelAll) break;
            }
        }
        finally { SetBusy(false); }
        if (lastInputs != null) await AnalyzeFilesAsync(lastInputs, lastAllRepos);
        // Pull sekmesindeki sayılar da güncellensin
        foreach (var path in groups.Select(g => g.Key))
        {
            var r = repos.FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (r != null) ReplaceRepo(await Task.Run(() => RepoInfo.CheckAsync(r.Path, r.Name, fetch: false)));
        }
    }

    internal static (string Text, Color Color, bool Uncommitted) Describe(char x, char y, bool isDir)
    {
        if (x == '?') return (isDir ? "Takip edilmeyen klasör (hiç commit edilmemiş)" : "Hiç commit edilmemiş", Red, true);
        if (x == '!') return ("Git yok sayıyor (.gitignore)", Gray, false);
        if (Git.IsUnmerged(x, y)) return ("ÇAKIŞMA (merge edilmemiş)", Red, true);
        if (x == 'A') return (y == 'M' ? "Yeni, stage'de + sonra değişmiş (hiç commit edilmemiş)" : "Yeni, stage'de (hiç commit edilmemiş)", Orange, true);
        if (x == 'D' || y == 'D') return ("Silinmiş (silme commit edilmemiş)", Orange, true);
        if (x == 'R') return ("Adı değişmiş (stage'de, commit bekliyor)", Orange, true);
        if (x != ' ' && y != ' ') return ("Stage'de + sonra tekrar değişmiş", Orange, true);
        if (y != ' ') return ("Değiştirilmiş (commit edilmemiş)", Orange, true);
        return ("Stage'de (commit bekliyor)", Orange, true);
    }

    void RefreshFileList()
    {
        var visible = fileRows.Where(r => !onlyPendingChk.Checked || r.Pending || r.Conflict).ToList();
        fileList.BeginUpdate();
        fileList.Items.Clear();
        foreach (var r in visible.Take(MaxRows))
        {
            var item = new ListViewItem(new[] { r.Rel, r.RepoName, r.Status, r.Remote }) { Tag = r, UseItemStyleForSubItems = false };
            item.SubItems[0].ForeColor = r.Color;
            item.SubItems[2].ForeColor = r.Color;
            item.SubItems[3].ForeColor = r.RemoteColor;
            if (r.Pending || r.Conflict) item.SubItems[2].Font = boldFont;
            fileList.Items.Add(item);
        }
        fileList.EndUpdate();

        if (fileRows.Count == 0 && lastInputs != null)
        {
            fileSummary.Text = lastAllRepos ? "Hiçbir repoda commit ya da push bekleyen dosya yok ✓" : "Dosya bulunamadı.";
            return;
        }
        var parts = new List<string> { $"{fileRows.Count} dosya" };
        void Add(string label, int n) { if (n > 0) parts.Add($"{n} {label}"); }
        Add("çakışmalı", fileRows.Count(r => r.Conflict));
        Add("commit edilmemiş", fileRows.Count(r => r.Uncommitted && !r.Conflict));
        Add("push edilmemiş", fileRows.Count(r => r.Unpushed));
        Add("uzakta değişmiş (pull)", fileRows.Count(r => r.RemoteChanged));
        Add("çakışma riskli", fileRows.Count(r => r.RemoteChanged && r.Uncommitted));
        Add("yok sayılan", fileRows.Count(r => r.Ignored));
        if (!parts.Skip(1).Any()) parts.Add("hepsi commit'li ve güncel ✓");
        var repoCount = fileRows.Select(r => r.RepoName).Distinct().Count();
        fileSummary.Text = string.Join(" · ", parts) + (repoCount > 1 ? $"  ({repoCount} repo)" : "") +
                           (visible.Count > MaxRows ? $"  (ilk {MaxRows} satır gösteriliyor)" : "");

        if (fileList.Items.Count == 1) fileList.Items[0].Selected = true;
    }

    void ClearFileDetails()
    {
        detailsVersion++;
        fileHeadline.Text = "";
        fileDetails.Text = "";
        commitList.Items.Clear();
    }

    async Task ShowFileDetailsAsync(FileRow r)
    {
        var ver = ++detailsVersion;
        commitList.Items.Clear();
        fileHeadline.Text = (r.IsDir ? "📁 " : "") + Path.GetFileName(r.Rel.TrimEnd('/')) + " — " + r.Status;
        fileHeadline.ForeColor = r.Color;
        var details = new List<string> { r.Full };
        if (r.RepoRoot == "") { fileDetails.Text = string.Join(Environment.NewLine, details); return; }

        var branch = (await Git.RunAsync(r.RepoRoot, "rev-parse", "--abbrev-ref", "HEAD")).Out.Trim();
        var upstream = await Git.RunAsync(r.RepoRoot, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}");
        details.Add($"Repo: {r.RepoRoot}   ·   Dal: {branch}" + (upstream.Ok ? $" → {upstream.Out.Trim()}" : " (uzak dal yok)"));

        var unpushed = new HashSet<string>();
        var commits = Array.Empty<string>();
        if (!r.Untracked && !r.Ignored && !r.IsDir)
        {
            if (upstream.Ok)
            {
                foreach (var h in (await Git.RunAsync(r.RepoRoot, "rev-list", "@{u}..HEAD", "--", r.Rel)).Out.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    unpushed.Add(h.Trim());
                int.TryParse((await Git.RunAsync(r.RepoRoot, "rev-list", "--count", "HEAD..@{u}", "--", r.Rel)).Out.Trim(), out var remoteNew);
                details.Add((unpushed.Count > 0 ? $"Push: bu dosyayı değiştiren {unpushed.Count} commit henüz push edilmemiş" : "Push: bu dosyanın tüm commit'leri uzakta da var") +
                            "   ·   " +
                            (remoteNew > 0 ? $"Pull: uzakta bu dosyaya {remoteNew} yeni commit var (son fetch'e göre)" : "Pull: uzakta yeni commit yok (son fetch'e göre)"));
                if (remoteNew > 0 && r.Uncommitted) details.Add("⚠ Çakışma riski: dosya hem yerelde (commit edilmemiş) hem uzakta değişmiş. Pull'dan önce commit edin ya da stash'leyin.");
            }
            var logArgs = new List<string> { "log", "-n", "100", "--format=%H%x1f%h%x1f%ad%x1f%an%x1f%s", "--date=format:%d.%m.%Y %H:%M" };
            if (File.Exists(r.Full)) logArgs.Add("--follow");
            logArgs.Add("--");
            logArgs.Add(r.Rel);
            commits = (await Git.RunAsync(r.RepoRoot, logArgs.ToArray())).Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (commits.Length > 0)
            {
                var f = commits[0].Split('\x1f');
                if (f.Length >= 5) details.Add($"Son commit: {f[1]}  {f[2]}  {f[3]} — {f[4]}");
            }
            else details.Add("Bu dosyaya ait commit yok.");
        }
        if (r.Conflict && !r.Untracked) details.Add("⚠ Bu dosya çakışmalı: <<<<<<< / >>>>>>> işaretlerini düzenleyip 'git add' + commit yapın.");

        if (ver != detailsVersion) return; // bu arada başka satır seçildi
        fileDetails.Text = string.Join(Environment.NewLine, details);
        commitList.BeginUpdate();
        foreach (var c in commits)
        {
            var f = c.Split('\x1f');
            if (f.Length < 5) continue;
            var isUnpushed = unpushed.Contains(f[0]);
            var item = new ListViewItem(new[] { f[1], f[2], f[3], !upstream.Ok ? "—" : isUnpushed ? "Push edilmedi" : "Uzakta var", f[4] });
            if (isUnpushed) item.ForeColor = Orange;
            commitList.Items.Add(item);
        }
        commitList.EndUpdate();
    }
}
